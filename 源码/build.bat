@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"
echo [1/3] 正在编译发布（单文件、自包含）...
dotnet publish "WeatherAlert\WeatherAlert.csproj" -c Release -o "publish" -v quiet
if errorlevel 1 (
  echo 编译失败，请检查是否已安装 .NET 8 SDK。
  pause
  exit /b 1
)
echo [2/3] 正在复制到 ..\天气预警.exe （请确认托盘中的天气预警已退出）...
copy /Y "publish\天气预警.exe" "..\天气预警.exe" >nul
if errorlevel 1 (
  echo 复制失败：目标文件可能正在运行，请先右键托盘图标退出“天气预警”后重试。
  pause
  exit /b 1
)
echo [3/3] 完成：..\天气预警.exe
pause