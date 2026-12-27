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

    public int DisplaySeconds => RemainingSeconds <= 0 ? 0 : (int)Math.Ceiling(RemainingSeconds);
}

public sealed class SkillTimerEngine
{
    public const double AlertDurationSeconds = 5.0;
    public const double PreWarningSeconds = 5.0;

    // Pre-cached formatted MM:SS strings for 0..3599s (populated lazily) -> 0 allocations in hot tick loops.
    private static readonly string?[] FormattedUnderHourCache = new string?[3600];

    private readonly List<SkillTimerState> _states = [];
    private readonly List<string> _expiredBuffer = [];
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

    public bool IsAnyRunning
    {
        get
        {
            for (int i = 0; i < _states.Count; i++)
                if (_states[i].IsRunning) return true;
            return false;
        }
    }

    public bool IsAnyAlerting
    {
        get
        {
            for (int i = 0; i < _states.Count; i++)
                if (_states[i].AlertSecondsLeft > 0) return true;
            return false;
        }
    }

    public bool IsAnyWarning
    {
        get
        {
            for (int i = 0; i < _states.Count; i++)
            {
                SkillTimerState s = _states[i];
                if (s.IsRunning && s.RemainingSeconds > 0 && s.RemainingSeconds <= PreWarningSeconds)
                    return true;
            }
            return false;
        }
    }

    public IReadOnlyList<string> Tick(double deltaSeconds)
    {
        if (deltaSeconds <= 0 || _states.Count == 0)
            return Array.Empty<string>();

        _expiredBuffer.Clear();
        for (int i = 0; i < _states.Count; i++)
        {
            SkillTimerState state = _states[i];
            if (state.AlertSecondsLeft > 0)
                state.AlertSecondsLeft = Math.Max(0, state.AlertSecondsLeft - deltaSeconds);

            if (!state.IsRunning)
                continue;

            state.RemainingSeconds -= deltaSeconds;
            if (state.RemainingSeconds <= 0)
            {
                _expiredBuffer.Add(state.Config.Name);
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

        return _expiredBuffer.Count == 0 ? Array.Empty<string>() : _expiredBuffer;
    }

    public void StartOrReset(int index)
    {
        if ((uint)index >= (uint)_states.Count)
            return;

        SkillTimerState s = _states[index];
        s.RemainingSeconds = s.Config.DurationSeconds;
        s.AlertSecondsLeft = 0;
        s.IsRunning = true;
    }

    public void TogglePause(int index)
    {
        if ((uint)index >= (uint)_states.Count)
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
        for (int i = 0; i < _states.Count; i++)
        {
            SkillTimerState s = _states[i];
            if (shouldStart && s.RemainingSeconds <= 0)
                s.RemainingSeconds = s.Config.DurationSeconds;
            s.IsRunning = shouldStart;
        }
        return shouldStart;
    }

    public void ResetAll()
    {
        for (int i = 0; i < _states.Count; i++)
        {
            SkillTimerState s = _states[i];
            s.RemainingSeconds = s.Config.DurationSeconds;
            s.AlertSecondsLeft = 0;
            s.IsRunning = false;
        }
    }

    public static string FormatTime(double seconds)
    {
        int total = seconds <= 0 ? 0 : (int)Math.Ceiling(seconds);
        return FormatSeconds(total);
    }

    public static string FormatSeconds(int total)
    {
        if (total < 0)
            total = 0;

        if (total < FormattedUnderHourCache.Length)
        {
            string? cached = FormattedUnderHourCache[total];
            if (cached is not null)
                return cached;

            int m = total / 60;
            int s = total % 60;
            string formatted = string.Create(5, (m, s), static (span, v) =>
            {
                span[0] = (char)('0' + v.m / 10);
                span[1] = (char)('0' + v.m % 10);
                span[2] = ':';
                span[3] = (char)('0' + v.s / 10);
                span[4] = (char)('0' + v.s % 10);
            });
            FormattedUnderHourCache[total] = formatted;
            return formatted;
        }

        int hours = total / 3600;
        int minutes = (total % 3600) / 60;
        int secs = total % 60;
        return $"{hours}:{minutes:D2}:{secs:D2}";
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

        byte[] buffer = new byte[44 + dataBytes];
        using var ms = new MemoryStream(buffer, writable: true);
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
        ms.Seek(gapSamples * 2, SeekOrigin.Current); // buffer is already zero-initialized
        WriteTone(bw, sampleRate, noteSamples, 1174.66, gain);

        return buffer;
    }

    private static void WriteTone(BinaryWriter bw, int sampleRate, int count, double freqHz, double gain)
    {
        double phaseStep = 2.0 * Math.PI * freqHz / sampleRate;
        double envStep = Math.PI / count;
        double scale = gain * short.MaxValue;
        for (int i = 0; i < count; i++)
        {
            double sample = Math.Sin(i * phaseStep) * Math.Sin(i * envStep) * scale;
            bw.Write((short)sample);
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
            Task.Run(() =>
            {
                using var stream = new MemoryStream(wav, writable: false);
                using var player = new SoundPlayer(stream);
                player.PlaySync();
            });
        }
        catch
        {
            // Ignore audio device failures so gameplay/UI is never interrupted.
        }
    }
}
