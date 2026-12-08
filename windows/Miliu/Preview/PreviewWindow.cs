// PreviewWindow.cs — 预览窗口（RDPreviewWindow 语义：单例、关闭回收播放器、不抢主窗口焦点语义）
//   默认静音（避免自动播放突然出声），提供 🔊 解锁；MediaFailed 显示可读错误。
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Miliu.Preview;

public sealed class PreviewWindow : Window
{
    private static PreviewWindow? _instance;
    private readonly MediaElement _player;
    private readonly TextBlock _status = new() { Foreground = System.Windows.Media.Brushes.Orange, Margin = new Thickness(10, 0, 0, 0) };
    private Button _muteBtn;
    private string? _tempSample;   // 我们生成的本地临时样本（hls-sample/direct-sample），关窗即删

    public static void ShowPreview(string title, string source, bool isLocalFile)
    {
        if (_instance == null || !_instance.IsLoaded)
            _instance = new PreviewWindow();
        _instance._tempSample = isLocalFile ? source : null;
        _instance._status.Text = "缓冲中…";
        _instance._player.Source = new Uri(source);
        _instance._player.Play();
        _instance.Show();
        _instance.Activate();
    }

    private PreviewWindow()
    {
        Width = 720;
        Height = 480;
        Background = System.Windows.Media.Brushes.Black;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        _player = new MediaElement
        {
            LoadedBehavior = MediaState.Manual,
            UnloadedBehavior = MediaState.Close,
            Stretch = Stretch.Uniform,
            Volume = 0,   // 默认静音：自动播放不惊扰用户，点 🔊 手动开声
        };
        _player.MediaFailed += (_, e) =>
            _status.Text = $"播放失败：{e.ErrorException.Message}";
        _player.MediaOpened += (_, _) => _status.Text = "播放中";
        _muteBtn = new Button { Content = "🔇 开声", Padding = new Thickness(10, 4, 10, 4) };
        _muteBtn.Click += (_, _) =>
        {
            _player.Volume = _player.Volume == 0 ? 1 : 0;
            _muteBtn.Content = _player.Volume == 0 ? "🔇 开声" : "🔊 静音";
        };
        Content = new DockPanel
        {
            LastChildFill = true,
            Children = { BuildControlBar(), _player },
        };
        Closed += (_, _) =>
        {
            try { _player.Close(); } catch { }
            try { if (_tempSample != null) System.IO.File.Delete(_tempSample); } catch { }
            _tempSample = null;
        };
    }

    private UIElement BuildControlBar()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Background = System.Windows.Media.Brushes.DimGray };
        Button play = new() { Content = "▶", Padding = new Thickness(10, 4, 10, 4) };
        Button pause = new() { Content = "⏸", Padding = new Thickness(10, 4, 10, 4) };
        Button stop = new() { Content = "⏹", Padding = new Thickness(10, 4, 10, 4) };
        play.Click += (_, _) => _player.Play();
        pause.Click += (_, _) => _player.Pause();
        stop.Click += (_, _) => _player.Stop();
        panel.Children.Add(play);
        panel.Children.Add(pause);
        panel.Children.Add(stop);
        panel.Children.Add(_muteBtn);
        panel.Children.Add(_status);
        DockPanel.SetDock(panel, Dock.Bottom);
        return panel;
    }
}
