using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SunriseProtocol;

public enum LampState
{
    Off,
    FadingIn,
    On,
    FadingOut,
}

public static class ProtocolConstants
{
    public const string StartMarker = "###";
    public const int BaudRate = 115200;

    public const ushort ServiceId = 125;
    public const string DeviceName = "MeadowSunrise";
    public const string CharacteristicUuid = "5a5a5a56-69ab-4a49-a2f2-de5b292458f3";
    public const int CharacteristicMaxLength = 100;

    public const int ConfigPayloadLength = 56;
    public const int ConfigFrameLength = 59;

    public const int TelemetryPayloadLength = 23;
    public const int TelemetryFrameLength = 26;

    public const int MaximumDurationSeconds = 99999;

    public static readonly TimeSpan Day = TimeSpan.FromHours(24);
}

public readonly struct LedColor : IEquatable<LedColor>
{
    public LedColor(byte red, byte green, byte blue)
    {
        Red = red;
        Green = green;
        Blue = blue;
    }

    public byte Red { get; }
    public byte Green { get; }
    public byte Blue { get; }

    public static LedColor Black => new LedColor(0, 0, 0);

    public static LedColor White => new LedColor(255, 255, 255);

    public LedColor Lerp(LedColor other, double amount)
    {
        var t = Clamp(amount, 0.0, 1.0);
        return new LedColor(
            (byte)Math.Round(Red + ((other.Red - Red) * t)),
            (byte)Math.Round(Green + ((other.Green - Green) * t)),
            (byte)Math.Round(Blue + ((other.Blue - Blue) * t)));
    }

    public LedColor Scale(double factor)
    {
        var t = Clamp(factor, 0.0, 1.0);
        return new LedColor(
            (byte)Math.Round(Red * t),
            (byte)Math.Round(Green * t),
            (byte)Math.Round(Blue * t));
    }

    public bool Equals(LedColor other)
    {
        return Red == other.Red && Green == other.Green && Blue == other.Blue;
    }

    public override bool Equals(object? obj)
    {
        return obj is LedColor other && Equals(other);
    }

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = Red.GetHashCode();
            hash = (hash * 397) ^ Green.GetHashCode();
            hash = (hash * 397) ^ Blue.GetHashCode();
            return hash;
        }
    }

    public static bool operator ==(LedColor left, LedColor right) => left.Equals(right);

    public static bool operator !=(LedColor left, LedColor right) => !left.Equals(right);

    private static double Clamp(double value, double minimum, double maximum)
    {
        if (value < minimum)
        {
            return minimum;
        }

        if (value > maximum)
        {
            return maximum;
        }

        return value;
    }
}

public readonly struct LampOutput
{
    public LampOutput(double brightness, LampState state, LedColor color, LedColor duty)
    {
        Brightness = brightness;
        State = state;
        Color = color;
        Duty = duty;
    }

    public double Brightness { get; }
    public LampState State { get; }
    public LedColor Color { get; }
    public LedColor Duty { get; }
}

public readonly struct SunriseSchedule : IEquatable<SunriseSchedule>
{
    public SunriseSchedule(
        TimeSpan wakeTime,
        TimeSpan fadeIn,
        TimeSpan stayOn,
        TimeSpan fadeOut,
        LedColor fadeInColor,
        LedColor peakColor,
        LedColor fadeOutColor)
    {
        WakeTime = NormalizeTimeOfDay(wakeTime);
        FadeIn = ClampDuration(fadeIn);
        StayOn = ClampDuration(stayOn);
        FadeOut = ClampDuration(fadeOut);
        FadeInColor = fadeInColor;
        PeakColor = peakColor;
        FadeOutColor = fadeOutColor;
    }

    public SunriseSchedule(TimeSpan wakeTime, TimeSpan fadeIn, TimeSpan stayOn, TimeSpan fadeOut)
        : this(
            wakeTime,
            fadeIn,
            stayOn,
            fadeOut,
            DefaultFadeInColor,
            DefaultPeakColor,
            DefaultFadeOutColor)
    {
    }

    public TimeSpan WakeTime { get; }
    public TimeSpan FadeIn { get; }
    public TimeSpan StayOn { get; }
    public TimeSpan FadeOut { get; }
    public LedColor FadeInColor { get; }
    public LedColor PeakColor { get; }
    public LedColor FadeOutColor { get; }

    public static LedColor DefaultFadeInColor => new LedColor(255, 90, 20);

    public static LedColor DefaultPeakColor => new LedColor(255, 214, 170);

    public static LedColor DefaultFadeOutColor => new LedColor(255, 40, 0);

    public static SunriseSchedule Default => new(
        new TimeSpan(6, 30, 0),
        TimeSpan.FromMinutes(30),
        TimeSpan.FromHours(12),
        TimeSpan.FromMinutes(30));

    public LampOutput Evaluate(TimeSpan timeOfDay)
    {
        var now = NormalizeTimeOfDay(timeOfDay);

        var sinceWake = now - WakeTime;
        if (sinceWake < TimeSpan.Zero)
        {
            sinceWake += ProtocolConstants.Day;
        }

        if (FadeIn > TimeSpan.Zero && sinceWake < FadeIn)
        {
            var progress = sinceWake.TotalSeconds / FadeIn.TotalSeconds;
            var color = FadeInColor.Lerp(PeakColor, progress);
            return new LampOutput(progress, LampState.FadingIn, color, color.Scale(progress));
        }

        var onEnd = FadeIn + StayOn;
        if (sinceWake < onEnd)
        {
            return new LampOutput(1.0, LampState.On, PeakColor, PeakColor);
        }

        var fadeOutEnd = onEnd + FadeOut;
        if (FadeOut > TimeSpan.Zero && sinceWake < fadeOutEnd)
        {
            var progress = (sinceWake - onEnd).TotalSeconds / FadeOut.TotalSeconds;
            var brightness = 1.0 - progress;
            var color = PeakColor.Lerp(FadeOutColor, progress);
            return new LampOutput(brightness, LampState.FadingOut, color, color.Scale(brightness));
        }

        return new LampOutput(0.0, LampState.Off, FadeOutColor, LedColor.Black);
    }

    public bool Equals(SunriseSchedule other)
    {
        return WakeTime == other.WakeTime
            && FadeIn == other.FadeIn
            && StayOn == other.StayOn
            && FadeOut == other.FadeOut
            && FadeInColor == other.FadeInColor
            && PeakColor == other.PeakColor
            && FadeOutColor == other.FadeOutColor;
    }

    public override bool Equals(object? obj)
    {
        return obj is SunriseSchedule other && Equals(other);
    }

    public override int GetHashCode()
    {
        unchecked
        {
            var hash = WakeTime.GetHashCode();
            hash = (hash * 397) ^ FadeIn.GetHashCode();
            hash = (hash * 397) ^ StayOn.GetHashCode();
            hash = (hash * 397) ^ FadeOut.GetHashCode();
            hash = (hash * 397) ^ FadeInColor.GetHashCode();
            hash = (hash * 397) ^ PeakColor.GetHashCode();
            hash = (hash * 397) ^ FadeOutColor.GetHashCode();
            return hash;
        }
    }

    public static bool operator ==(SunriseSchedule left, SunriseSchedule right) => left.Equals(right);

    public static bool operator !=(SunriseSchedule left, SunriseSchedule right) => !left.Equals(right);

    public static TimeSpan NormalizeTimeOfDay(TimeSpan value)
    {
        var ticks = value.Ticks % ProtocolConstants.Day.Ticks;
        if (ticks < 0)
        {
            ticks += ProtocolConstants.Day.Ticks;
        }

        return TimeSpan.FromTicks(ticks);
    }

    public static TimeSpan ClampDuration(TimeSpan value)
    {
        if (value < TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        var maximum = TimeSpan.FromSeconds(ProtocolConstants.MaximumDurationSeconds);
        return value > maximum ? maximum : value;
    }
}

public sealed class ConfigPacket
{
    public ConfigPacket(TimeSpan currentTime, SunriseSchedule schedule, int checksum)
    {
        CurrentTime = currentTime;
        Schedule = schedule;
        Checksum = checksum;
    }

    public TimeSpan CurrentTime { get; }
    public SunriseSchedule Schedule { get; }
    public int Checksum { get; }
}

public sealed class TelemetryPacket
{
    public TelemetryPacket(
        TimeSpan currentTime,
        int brightnessPercent,
        LampState state,
        LedColor dutyColor,
        int checksum)
    {
        CurrentTime = currentTime;
        BrightnessPercent = brightnessPercent;
        State = state;
        DutyColor = dutyColor;
        Checksum = checksum;
    }

    public TimeSpan CurrentTime { get; }
    public int BrightnessPercent { get; }
    public LampState State { get; }
    public LedColor DutyColor { get; }
    public int Checksum { get; }

    public double Brightness => BrightnessPercent / 100.0;

    public string StateText
    {
        get
        {
            return State switch
            {
                LampState.Off => "Off",
                LampState.FadingIn => "Fading in",
                LampState.On => "On",
                LampState.FadingOut => "Fading out",
                _ => "Unknown",
            };
        }
    }
}

public static class SunriseLampProtocol
{
    public static int ComputeChecksum(string payload)
    {
        if (payload == null)
        {
            throw new ArgumentNullException(nameof(payload));
        }

        var sum = 0;
        for (var i = 0; i < payload.Length; i++)
        {
            sum += payload[i];
        }

        return sum % 1000;
    }

    public static string BuildConfig(TimeSpan currentTime, SunriseSchedule schedule)
    {
        var payload = new StringBuilder(ProtocolConstants.ConfigPayloadLength);
        payload.Append(ProtocolConstants.StartMarker);
        payload.Append('C');
        payload.Append(FormatTimeOfDay(currentTime));
        payload.Append(FormatHourMinute(schedule.WakeTime));
        payload.Append(FormatDurationSeconds(schedule.FadeIn));
        payload.Append(FormatDurationSeconds(schedule.StayOn));
        payload.Append(FormatDurationSeconds(schedule.FadeOut));
        payload.Append(FormatColor(schedule.FadeInColor));
        payload.Append(FormatColor(schedule.PeakColor));
        payload.Append(FormatColor(schedule.FadeOutColor));

        var checksum = ComputeChecksum(payload.ToString());
        payload.Append(checksum.ToString("D3", CultureInfo.InvariantCulture));
        payload.Append("\r\n");

        return payload.ToString();
    }

    public static string BuildTelemetry(TimeSpan currentTime, LampOutput output)
    {
        var percent = Clamp((int)Math.Round(output.Brightness * 100.0), 0, 100);

        var payload = new StringBuilder(ProtocolConstants.TelemetryPayloadLength);
        payload.Append(ProtocolConstants.StartMarker);
        payload.Append('T');
        payload.Append(FormatTimeOfDay(currentTime));
        payload.Append(percent.ToString("D3", CultureInfo.InvariantCulture));
        payload.Append(StateToChar(output.State));
        payload.Append(FormatColor(output.Duty));

        var checksum = ComputeChecksum(payload.ToString());
        payload.Append(checksum.ToString("D3", CultureInfo.InvariantCulture));
        payload.Append("\r\n");

        return payload.ToString();
    }

    public static bool TryParseConfig(string frame, out ConfigPacket? packet, out string error)
    {
        packet = null;
        error = string.Empty;

        if (frame == null)
        {
            error = "Frame is null.";
            return false;
        }

        frame = frame.TrimEnd('\r', '\n');

        if (frame.Length != ProtocolConstants.ConfigFrameLength)
        {
            error = $"Expected {ProtocolConstants.ConfigFrameLength} characters, got {frame.Length}.";
            return false;
        }

        if (!frame.StartsWith(ProtocolConstants.StartMarker, StringComparison.Ordinal))
        {
            error = "Missing start marker.";
            return false;
        }

        if (frame[3] != 'C')
        {
            error = "Unexpected frame type.";
            return false;
        }

        if (!TryParseTimeOfDay(frame, 4, true, out var currentTime, out error))
        {
            error = $"Current time: {error}";
            return false;
        }

        if (!TryParseHourMinute(frame, 10, out var wakeTime, out error))
        {
            error = $"Wake time: {error}";
            return false;
        }

        if (!TryParseDuration(frame, 14, out var fadeIn, out error))
        {
            error = $"Fade in: {error}";
            return false;
        }

        if (!TryParseDuration(frame, 19, out var stayOn, out error))
        {
            error = $"Stay on: {error}";
            return false;
        }

        if (!TryParseDuration(frame, 24, out var fadeOut, out error))
        {
            error = $"Fade out: {error}";
            return false;
        }

        if (!TryParseColor(frame, 29, out var fadeInColor, out error))
        {
            error = $"Fade in color: {error}";
            return false;
        }

        if (!TryParseColor(frame, 38, out var peakColor, out error))
        {
            error = $"Peak color: {error}";
            return false;
        }

        if (!TryParseColor(frame, 47, out var fadeOutColor, out error))
        {
            error = $"Fade out color: {error}";
            return false;
        }

        if (!TryParseNumber(frame, 56, 3, 0, 999, out var checksum, out error))
        {
            error = $"Checksum: {error}";
            return false;
        }

        var expected = ComputeChecksum(frame.Substring(0, ProtocolConstants.ConfigPayloadLength));
        if (checksum != expected)
        {
            error = $"Checksum mismatch: got {checksum:D3}, expected {expected:D3}.";
            return false;
        }

        packet = new ConfigPacket(
            currentTime,
            new SunriseSchedule(
                wakeTime,
                fadeIn,
                stayOn,
                fadeOut,
                fadeInColor,
                peakColor,
                fadeOutColor),
            checksum);
        return true;
    }

    public static bool TryParseTelemetry(string frame, out TelemetryPacket? packet, out string error)
    {
        packet = null;
        error = string.Empty;

        if (frame == null)
        {
            error = "Frame is null.";
            return false;
        }

        frame = frame.TrimEnd('\r', '\n');

        if (frame.Length != ProtocolConstants.TelemetryFrameLength)
        {
            error = $"Expected {ProtocolConstants.TelemetryFrameLength} characters, got {frame.Length}.";
            return false;
        }

        if (!frame.StartsWith(ProtocolConstants.StartMarker, StringComparison.Ordinal))
        {
            error = "Missing start marker.";
            return false;
        }

        if (frame[3] != 'T')
        {
            error = "Unexpected frame type.";
            return false;
        }

        if (!TryParseTimeOfDay(frame, 4, true, out var currentTime, out error))
        {
            error = $"Current time: {error}";
            return false;
        }

        if (!TryParseNumber(frame, 10, 3, 0, 100, out var brightnessPercent, out error))
        {
            error = $"Brightness: {error}";
            return false;
        }

        if (!TryParseState(frame[13], out var state, out error))
        {
            return false;
        }

        if (!TryParseColor(frame, 14, out var dutyColor, out error))
        {
            error = $"Duty color: {error}";
            return false;
        }

        if (!TryParseNumber(frame, 23, 3, 0, 999, out var checksum, out error))
        {
            error = $"Checksum: {error}";
            return false;
        }

        var expected = ComputeChecksum(frame.Substring(0, ProtocolConstants.TelemetryPayloadLength));
        if (checksum != expected)
        {
            error = $"Checksum mismatch: got {checksum:D3}, expected {expected:D3}.";
            return false;
        }

        packet = new TelemetryPacket(currentTime, brightnessPercent, state, dutyColor, checksum);
        return true;
    }

    private static string FormatTimeOfDay(TimeSpan value)
    {
        var normalized = SunriseSchedule.NormalizeTimeOfDay(value);
        return ((int)normalized.TotalHours).ToString("D2", CultureInfo.InvariantCulture)
            + normalized.Minutes.ToString("D2", CultureInfo.InvariantCulture)
            + normalized.Seconds.ToString("D2", CultureInfo.InvariantCulture);
    }

    private static string FormatHourMinute(TimeSpan value)
    {
        var normalized = SunriseSchedule.NormalizeTimeOfDay(value);
        return ((int)normalized.TotalHours).ToString("D2", CultureInfo.InvariantCulture)
            + normalized.Minutes.ToString("D2", CultureInfo.InvariantCulture);
    }

    private static string FormatDurationSeconds(TimeSpan value)
    {
        var seconds = SunriseSchedule.ClampDuration(value);
        return ((int)Math.Round(seconds.TotalSeconds)).ToString("D5", CultureInfo.InvariantCulture);
    }

    private static string FormatColor(LedColor color)
    {
        return color.Red.ToString("D3", CultureInfo.InvariantCulture)
            + color.Green.ToString("D3", CultureInfo.InvariantCulture)
            + color.Blue.ToString("D3", CultureInfo.InvariantCulture);
    }

    private static char StateToChar(LampState state)
    {
        return state switch
        {
            LampState.Off => 'O',
            LampState.FadingIn => 'I',
            LampState.On => 'N',
            LampState.FadingOut => 'F',
            _ => 'O',
        };
    }

    private static bool TryParseState(char value, out LampState state, out string error)
    {
        error = string.Empty;
        switch (value)
        {
            case 'O':
                state = LampState.Off;
                return true;
            case 'I':
                state = LampState.FadingIn;
                return true;
            case 'N':
                state = LampState.On;
                return true;
            case 'F':
                state = LampState.FadingOut;
                return true;
            default:
                state = LampState.Off;
                error = $"State '{value}' is not valid.";
                return false;
        }
    }

    private static bool TryParseTimeOfDay(
        string text,
        int offset,
        bool includeSeconds,
        out TimeSpan value,
        out string error)
    {
        value = TimeSpan.Zero;
        var length = includeSeconds ? 6 : 4;

        if (!TryParseNumber(text, offset, length, 0, includeSeconds ? 235959 : 2359, out var number, out error))
        {
            return false;
        }

        int hours;
        int minutes;
        int seconds;

        if (includeSeconds)
        {
            hours = number / 10000;
            minutes = (number / 100) % 100;
            seconds = number % 100;
        }
        else
        {
            hours = number / 100;
            minutes = number % 100;
            seconds = 0;
        }

        if (hours > 23)
        {
            error = "Hours must be 00-23.";
            return false;
        }

        if (minutes > 59)
        {
            error = "Minutes must be 00-59.";
            return false;
        }

        if (seconds > 59)
        {
            error = "Seconds must be 00-59.";
            return false;
        }

        value = new TimeSpan(hours, minutes, seconds);
        return true;
    }

    private static bool TryParseHourMinute(string text, int offset, out TimeSpan value, out string error)
    {
        return TryParseTimeOfDay(text, offset, false, out value, out error);
    }

    private static bool TryParseDuration(string text, int offset, out TimeSpan value, out string error)
    {
        value = TimeSpan.Zero;

        if (!TryParseNumber(
                text,
                offset,
                5,
                0,
                ProtocolConstants.MaximumDurationSeconds,
                out var seconds,
                out error))
        {
            return false;
        }

        value = TimeSpan.FromSeconds(seconds);
        return true;
    }

    private static bool TryParseColor(string text, int offset, out LedColor color, out string error)
    {
        color = LedColor.Black;

        if (!TryParseNumber(text, offset, 3, 0, 255, out var red, out error))
        {
            error = $"Red: {error}";
            return false;
        }

        if (!TryParseNumber(text, offset + 3, 3, 0, 255, out var green, out error))
        {
            error = $"Green: {error}";
            return false;
        }

        if (!TryParseNumber(text, offset + 6, 3, 0, 255, out var blue, out error))
        {
            error = $"Blue: {error}";
            return false;
        }

        color = new LedColor((byte)red, (byte)green, (byte)blue);
        return true;
    }

    private static bool TryParseNumber(
        string text,
        int offset,
        int length,
        int minimum,
        int maximum,
        out int value,
        out string error)
    {
        value = 0;
        error = string.Empty;

        for (var i = 0; i < length; i++)
        {
            var c = text[offset + i];
            if (c < '0' || c > '9')
            {
                error = "Contains a non-digit character.";
                return false;
            }
        }

        if (!int.TryParse(
                text.Substring(offset, length),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out value))
        {
            error = "Could not parse number.";
            return false;
        }

        if (value < minimum || value > maximum)
        {
            error = $"Value {value} is outside {minimum}-{maximum}.";
            return false;
        }

        return true;
    }

    private static int Clamp(int value, int minimum, int maximum)
    {
        if (value < minimum)
        {
            return minimum;
        }

        if (value > maximum)
        {
            return maximum;
        }

        return value;
    }
}

public sealed class ConfigFramer
{
    private readonly StringBuilder _buffer = new StringBuilder();

    public void Reset()
    {
        _buffer.Clear();
    }

    public IReadOnlyList<ConfigPacket> Append(string text, List<string>? errors)
    {
        if (!string.IsNullOrEmpty(text))
        {
            _buffer.Append(text);
        }

        var packets = new List<ConfigPacket>();

        while (true)
        {
            var current = _buffer.ToString();
            var startIndex = current.IndexOf(ProtocolConstants.StartMarker, StringComparison.Ordinal);

            if (startIndex < 0)
            {
                if (_buffer.Length > 2)
                {
                    _buffer.Remove(0, _buffer.Length - 2);
                }

                break;
            }

            if (startIndex > 0)
            {
                _buffer.Remove(0, startIndex);
                current = _buffer.ToString();
            }

            if (current.Length < ProtocolConstants.ConfigFrameLength)
            {
                break;
            }

            var candidate = current.Substring(0, ProtocolConstants.ConfigFrameLength);
            if (SunriseLampProtocol.TryParseConfig(candidate, out var packet, out var error))
            {
                packets.Add(packet!);
                _buffer.Remove(0, ProtocolConstants.ConfigFrameLength);
            }
            else
            {
                errors?.Add($"frame='{candidate}' {error}");
                _buffer.Remove(0, 1);
            }
        }

        if (_buffer.Length > 4096)
        {
            _buffer.Clear();
        }

        return packets;
    }
}

public sealed class TelemetryFramer
{
    private readonly StringBuilder _buffer = new StringBuilder();

    public void Reset()
    {
        _buffer.Clear();
    }

    public IReadOnlyList<string> Append(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return Array.Empty<string>();
        }

        _buffer.Append(text);
        var lines = new List<string>();

        while (true)
        {
            var current = _buffer.ToString();
            var newlineIndex = current.IndexOf('\n');
            if (newlineIndex < 0)
            {
                break;
            }

            var line = current.Substring(0, newlineIndex);
            if (line.EndsWith("\r", StringComparison.Ordinal))
            {
                line = line.Substring(0, line.Length - 1);
            }

            lines.Add(line);
            _buffer.Remove(0, newlineIndex + 1);
        }

        if (_buffer.Length > 4096)
        {
            _buffer.Clear();
        }

        return lines;
    }
}
