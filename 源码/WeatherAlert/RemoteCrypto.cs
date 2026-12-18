using System.Security.Cryptography;
using System.Text;

namespace WeatherAlert;

internal sealed class RemoteKeys
{
    public byte[] EncKey { get; init; } = Array.Empty<byte>();
    public string ChannelId { get; init; } = "";
    public string StateTopic { get; init; } = "";
    public string CmdTopic { get; init; } = "";
    public string EvtTopic { get; init; } = "";
}

/// <summary>
/// 手机远程控制的应用层安全：20 位 Base32 配对码 → AES-256-GCM 端到端加密；
/// 主题名只暴露不可逆的频道哈希，公共 MQTT 中继无法读取或篡改指令与状态。
/// Android 端使用完全相同的算法（见 apk/src/RemoteCrypto.java）。
/// </summary>
internal static class RemoteCrypto
{
    public const int PairKeyLength = 20;
    private const string Alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // 去掉易混淆的 I O 0 1
    public const string AadCmd = "wa-cmd-v2";
    public const string AadState = "wa-state-v2";
    public const string AadEvt = "wa-evt-v2";

    public static string GeneratePairKey()
    {
        byte[] bytes = RandomNumberGenerator.GetBytes(PairKeyLength);
        var sb = new StringBuilder(PairKeyLength);
        for (int i = 0; i < bytes.Length; i++) sb.Append(Alphabet[bytes[i] % Alphabet.Length]);
        return sb.ToString();
    }

    public static string NormalizePairKey(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        var sb = new StringBuilder(PairKeyLength);
        foreach (char c in raw.Trim().ToUpperInvariant())
        {
            if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9')) sb.Append(c);
            if (sb.Length == PairKeyLength) break;
        }
        return sb.ToString();
    }

    public static string FormatPairKey(string? raw)
    {
        string norm = NormalizePairKey(raw);
        if (norm.Length != PairKeyLength) return norm;
        var sb = new StringBuilder();
        for (int i = 0; i < norm.Length; i++)
        {
            if (i > 0 && i % 5 == 0) sb.Append('-');
            sb.Append(norm[i]);
        }
        return sb.ToString();
    }

    public static RemoteKeys Derive(string pairKey)
    {
        string norm = NormalizePairKey(pairKey);
        byte[] secret = SHA256.HashData(Encoding.UTF8.GetBytes("WeatherAlert-Remote-Key-v1|" + norm));
        byte[] encKey = HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes("enc"));
        byte[] chanHash = SHA256.HashData(Encoding.UTF8.GetBytes("WeatherAlert-Remote-Channel-v1|" + norm));
        string channel = Convert.ToHexString(chanHash).ToLowerInvariant()[..20];
        return new RemoteKeys
        {
            EncKey = encKey,
            ChannelId = channel,
            StateTopic = $"wa/v2/{channel}/state",
            CmdTopic = $"wa/v2/{channel}/cmd",
            EvtTopic = $"wa/v2/{channel}/evt",
        };
    }

    public static string Encrypt(byte[] key, string aad, string plaintext)
    {
        byte[] nonce = RandomNumberGenerator.GetBytes(12);
        byte[] pt = Encoding.UTF8.GetBytes(plaintext);
        byte[] ct = new byte[pt.Length];
        byte[] tag = new byte[16];
        using (var aes = new AesGcm(key, 16))
            aes.Encrypt(nonce, pt, ct, tag, Encoding.UTF8.GetBytes(aad));
        byte[] outBuf = new byte[1 + 12 + ct.Length + 16];
        outBuf[0] = 1;
        Buffer.BlockCopy(nonce, 0, outBuf, 1, 12);
        Buffer.BlockCopy(ct, 0, outBuf, 13, ct.Length);
        Buffer.BlockCopy(tag, 0, outBuf, 13 + ct.Length, 16);
        return Convert.ToBase64String(outBuf);
    }

    public static string? TryDecrypt(byte[] key, string aad, byte[] payload)
    {
        try
        {
            string text = Encoding.ASCII.GetString(payload).Trim();
            byte[] buf = Convert.FromBase64String(text);
            if (buf.Length < 1 + 12 + 16 || buf[0] != 1) return null;
            int ctLen = buf.Length - 1 - 12 - 16;
            byte[] nonce = new byte[12];
            byte[] ct = new byte[ctLen];
            byte[] tag = new byte[16];
            Buffer.BlockCopy(buf, 1, nonce, 0, 12);
            Buffer.BlockCopy(buf, 13, ct, 0, ctLen);
            Buffer.BlockCopy(buf, 13 + ctLen, tag, 0, 16);
            byte[] pt = new byte[ctLen];
            using (var aes = new AesGcm(key, 16))
                aes.Decrypt(nonce, ct, tag, pt, Encoding.UTF8.GetBytes(aad));
            return Encoding.UTF8.GetString(pt);
        }
        catch
        {
            return null;
        }
    }

    public static bool FixedTimeEquals(string a, string b)
    {
        byte[] ba = Encoding.UTF8.GetBytes(a);
        byte[] bb = Encoding.UTF8.GetBytes(b);
        return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
    }
}