using System.Media;

namespace MapleGlass;

public sealed class SkillTimerState
{
    public SkillTimerConfig Config { get; }
    public double RemainingSeconds { get; set; }
    public bool IsRunning { get; set; }
    public double AlertSecondsLeft { get; set; }

    public SkillTimerState(SkillTimerConfig config)
    {
        Config = config;
        RemainingSeconds = Math.Clamp(config.DurationSeconds, 5, 86400);
    }
}

public sealed class SkillTimerEngine
{
    public const double AlertDurationSeconds = 5.0;
    public const double PreWarningSeconds = 5.0;

    private readonly List<SkillTimerState> _states = [];
    public IReadOnlyList<SkillTimerState> States => _states;

    public SkillTimerEngine(IEnumerable<SkillTimerConfig> configs)
    {
        Reload(configs);
    }

    public void Reload(IEnumerable<SkillTimerConfig> configs)
    {
        _states.Clear();
        foreach (SkillTimerConfig cfg in configs)
        {
            if (cfg.Enabled)
                _states.Add(new SkillTimerState(cfg));
        }
    }

    public bool IsAnyRunning => _states.Any(s => s.IsRunning);
    public bool IsAnyAlerting => _states.Any(s => s.AlertSecondsLeft > 0);
    public bool IsAnyWarning => _states.Any(s => s.IsRunning && s.RemainingSeconds > 0 && s.RemainingSeconds <= PreWarningSeconds);

    public IReadOnlyList<string> Tick(double deltaSeconds)
    {
        if (deltaSeconds <= 0)
            return [];

        List<string>? expired = null;
        foreach (SkillTimerState state in _states)
        {
            if (state.AlertSecondsLeft > 0)
                state.AlertSecondsLeft = Math.Max(0, state.AlertSecondsLeft - deltaSeconds);

            if (!state.IsRunning)
                continue;

            state.RemainingSeconds -= deltaSeconds;
            if (state.RemainingSeconds <= 0)
            {
                expired ??= [];
                expired.Add(state.Config.Name);
                state.AlertSecondsLeft = AlertDurationSeconds;

                if (state.Config.AutoLoop)
                {
                    state.RemainingSeconds = state.Config.DurationSeconds;
                }
                else
                {
                    state.RemainingSeconds = 0;
                    state.IsRunning = false;
                }
            }
        }

        return (IReadOnlyList<string>?)expired ?? [];
    }

    public void StartOrReset(int index)
    {
        if (index < 0 || index >= _states.Count)
            return;

        SkillTimerState s = _states[index];
        s.RemainingSeconds = s.Config.DurationSeconds;
        s.AlertSecondsLeft = 0;
        s.IsRunning = true;
    }

    public void TogglePause(int index)
    {
        if (index < 0 || index >= _states.Count)
            return;

        SkillTimerState s = _states[index];
        if (!s.IsRunning && s.RemainingSeconds <= 0)
            s.RemainingSeconds = s.Config.DurationSeconds;
        s.IsRunning = !s.IsRunning;
    }

    public bool ToggleAll()
    {
        if (_states.Count == 0)
            return false;

        bool shouldStart = !IsAnyRunning;
        foreach (SkillTimerState s in _states)
        {
            if (shouldStart && s.RemainingSeconds <= 0)
                s.RemainingSeconds = s.Config.DurationSeconds;
            s.IsRunning = shouldStart;
        }
        return shouldStart;
    }

    public void ResetAll()
    {
        foreach (SkillTimerState s in _states)
        {
            s.RemainingSeconds = s.Config.DurationSeconds;
            s.AlertSecondsLeft = 0;
            s.IsRunning = false;
        }
    }

    public static string FormatTime(double seconds)
    {
        int total = seconds <= 0 ? 0 : (int)Math.Ceiling(seconds);
        int hours = total / 3600;
        int minutes = (total % 3600) / 60;
        int secs = total % 60;
        return hours > 0
            ? $"{hours}:{minutes:D2}:{secs:D2}"
            : $"{minutes:D2}:{secs:D2}";
    }
}

internal static class ChimePlayer
{
    private static readonly object CacheLock = new();
    private static int _cachedVolume = -1;
    private static byte[]? _cachedWav;

    public static byte[] BuildDoubleChimeWav(int volumePercent = 70)
    {
        const int sampleRate = 22050;
        const int noteSamples = sampleRate / 10; // 100ms per note
        const int gapSamples = sampleRate / 25;  // 40ms gap
        int totalSamples = noteSamples * 2 + gapSamples;
        int dataBytes = totalSamples * 2;
        double gain = AppSettings.ClampVolume(volumePercent) / 100.0 * 0.55;

        using var ms = new MemoryStream(44 + dataBytes);
        using var bw = new BinaryWriter(ms);

        bw.Write("RIFF"u8);
        bw.Write(36 + dataBytes);
        bw.Write("WAVE"u8);
        bw.Write("fmt "u8);
        bw.Write(16);
        bw.Write((short)1); // PCM
        bw.Write((short)1); // mono
        bw.Write(sampleRate);
        bw.Write(sampleRate * 2);
        bw.Write((short)2);
        bw.Write((short)16);
        bw.Write("data"u8);
        bw.Write(dataBytes);

        WriteTone(bw, sampleRate, noteSamples, 880.0, gain);
        for (int i = 0; i < gapSamples; i++) bw.Write((short)0);
        WriteTone(bw, sampleRate, noteSamples, 1174.66, gain);

        return ms.ToArray();
    }

    private static void WriteTone(BinaryWriter bw, int sampleRate, int count, double freqHz, double gain)
    {
        for (int i = 0; i < count; i++)
        {
            double t = (double)i / sampleRate;
            double env = Math.Sin(Math.PI * i / count); // smooth envelope avoids clicks
            double sample = Math.Sin(2.0 * Math.PI * freqHz * t) * env * gain;
            bw.Write((short)(sample * short.MaxValue));
        }
    }

    public static void PlayAsync(int volumePercent = 70)
    {
        int clamped = AppSettings.ClampVolume(volumePercent);
        if (clamped <= 0)
            return;

        byte[] wav;
        lock (CacheLock)
        {
            if (_cachedWav is null || _cachedVolume != clamped)
            {
                _cachedWav = BuildDoubleChimeWav(clamped);
                _cachedVolume = clamped;
            }
            wav = _cachedWav;
        }

        try
        {
            var stream = new MemoryStream(wav, writable: false);
            var player = new SoundPlayer(stream);
            // shortcut: plays fire-and-forget on threadpool; fine for rare timer chimes
            Task.Run(() =>
            {
                using (stream)
                using (player)
                    player.PlaySync();
            });
        }
        catch
        {
            // Ignore audio device failures so gameplay/UI is never interrupted.
        }
    }
}
