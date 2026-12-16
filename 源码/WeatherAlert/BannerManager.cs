namespace WeatherAlert;

internal sealed class BannerManager : IDisposable
{
    private readonly Queue<(WeatherAlert Alert, int? Duration)> _queue = new();
    private BannerForm? _current;
    private bool _disposed;

    public int DurationSeconds { get; set; } = 15;
    public bool SoundEnabled { get; set; } = true;

    /// <summary>把回调派发回 UI 线程（默认直接执行，TrayAppContext 会传入 Control.BeginInvoke）</summary>
    public Action<Action>? Dispatcher { get; set; }

    /// <summary>用户点击了顶部小窗（请求打开主界面查看详情）</summary>
    public event Action<WeatherAlert>? DetailsRequested;

    public bool IsShowing => _current != null;

    public void Enqueue(WeatherAlert alert, int? durationSeconds = null)
    {
        if (_disposed) return;
        if (_current != null && _current.AlertId == alert.Id) return;
        if (_queue.Any(x => x.Alert.Id == alert.Id)) return;
        _queue.Enqueue((alert, durationSeconds));
        ShowNext();
    }

    private void ShowNext()
    {
        if (_disposed || _current != null || _queue.Count == 0) return;
        var item = _queue.Dequeue();
        int duration = Math.Clamp(item.Duration ?? DurationSeconds, 1, 600);
        var form = new BannerForm(item.Alert, duration, SoundEnabled && item.Alert.Level >= AlertLevel.Orange);
        _current = form;
        form.Finished += f =>
        {
            if (ReferenceEquals(_current, f)) _current = null;
            if (_disposed) return;
            if (Dispatcher != null) Dispatcher(ShowNext);
            else ShowNext();
        };
        form.DetailsRequested += a => DetailsRequested?.Invoke(a);
        try
        {
            form.Show();
            Log.Info($"弹出顶部小窗：{item.Alert.Title}（{duration} 秒）");
        }
        catch (Exception ex)
        {
            Log.Error("顶部小窗显示失败", ex);
            if (ReferenceEquals(_current, form)) _current = null;
            ShowNext();
        }
    }

    public void CloseAll()
    {
        _queue.Clear();
        try { _current?.Finish(); } catch { }
        _current = null;
    }

    public void Dispose()
    {
        _disposed = true;
        CloseAll();
    }
}