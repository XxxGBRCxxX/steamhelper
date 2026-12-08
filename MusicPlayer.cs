using System.IO;
using System.Windows.Media;

namespace SteamHelper;

/// <summary>本地背景音乐播放器（WPF MediaPlayer，支持 mp3/wav/m4a 等系统解码格式）。</summary>
public static class MusicPlayer
{
    private static readonly MediaPlayer Player = new();
    private static readonly List<string> Tracks = new();
    private static int _index;
    private static bool _initialized;

    public static bool IsPlaying { get; private set; }
    public static IReadOnlyList<string> Playlist => Tracks;
    public static int CurrentIndex => _index;
    public static string CurrentName => _index >= 0 && _index < Tracks.Count ? Path.GetFileName(Tracks[_index]) : "";

    static MusicPlayer()
    {
        Player.MediaEnded += (_, _) => Next();
        Player.MediaFailed += (_, _) => { IsPlaying = false; };
    }

    public static void Load()
    {
        _initialized = true;
        Tracks.Clear();
        foreach (var f in App.Settings.Data.MusicFiles)
            if (File.Exists(f)) Tracks.Add(f);
        _index = Math.Clamp(App.Settings.Data.MusicIndex, 0, Math.Max(0, Tracks.Count - 1));
        Player.Volume = Math.Clamp(App.Settings.Data.MusicVolume, 0, 1);
    }

    public static void Reload()
    {
        Load();
        if (App.Settings.Data.BgMusicEnabled && Tracks.Count > 0) Play();
        else Stop();
    }

    public static void Play()
    {
        if (!_initialized) Load();
        if (Tracks.Count == 0) return;

        if (_index < 0 || _index >= Tracks.Count) _index = 0;
        try
        {
            Player.Open(new Uri(Tracks[_index]));
            Player.Play();
            IsPlaying = true;
        }
        catch
        {
            IsPlaying = false;
        }
    }

    public static void Pause()
    {
        try { Player.Pause(); } catch { /* 忽略 */ }
        IsPlaying = false;
    }

    public static void Stop()
    {
        try { Player.Stop(); Player.Close(); } catch { /* 忽略 */ }
        IsPlaying = false;
    }

    public static void Next()
    {
        if (Tracks.Count == 0) return;

        _index = App.Settings.Data.MusicMode == "随机"
            ? Random.Shared.Next(Tracks.Count)
            : (_index + 1) % Tracks.Count;

        App.Settings.Data.MusicIndex = _index;
        App.Settings.Save();
        Play();
    }

    public static void Prev()
    {
        if (Tracks.Count == 0) return;
        _index = (_index - 1 + Tracks.Count) % Tracks.Count;
        App.Settings.Data.MusicIndex = _index;
        App.Settings.Save();
        Play();
    }

    public static void SetVolume(double volume)
    {
        Player.Volume = Math.Clamp(volume, 0, 1);
    }

    public static void ApplySettings()
    {
        Load();
        Player.Volume = Math.Clamp(App.Settings.Data.MusicVolume, 0, 1);
        if (App.Settings.Data.BgMusicEnabled && Tracks.Count > 0 && !IsPlaying) Play();
        if (!App.Settings.Data.BgMusicEnabled) Stop();
    }
}
