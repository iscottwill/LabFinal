using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SunriseProtocol;

// Shared protocol/domain types used by BOTH the Meadow firmware and the desktop GUI.
// Keeping this in its own project avoids duplicating logic and guarantees both sides
// agree on frame formats, validation, and schedule math.
public enum LampState
{
    // The discrete states the sunrise lamp can be in; used by schedule evaluation and telemetry.
    Off,
    FadingIn,
    On,
    FadingOut,
}

// Central place for wire-format constants. Both apps reference these so magic numbers
// (frame sizes, IDs, limits) stay consistent and self-documenting.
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

// Small immutable value object (struct) representing an RGB color.
// Immutability + value equality make it safe to pass around and compare.
public readonly struct LedColor : IEquatable<LedColor>
{
    public LedColor(byte red, byte green, byte blue)
    {
        // Constructor assigns the three channel components; bytes naturally enforce 0-255.
        Red = red;
        Green = green;
        Blue = blue;
    }

    // Read-only properties: color cannot be mutated after construction.
    public byte Red { get; }
    public byte Green { get; }
    public byte Blue { get; }

    // Named factory-like properties for common colors (clearer than repeating literals).
    public static LedColor Black => new LedColor(0, 0, 0);

    public static LedColor White => new LedColor(255, 255, 255);

    // Linear interpolation between two colors; used to compute smooth fade transitions.
    public LedColor Lerp(LedColor other, double amount)
    {
        var t = Clamp(amount, 0.0, 1.0);
        return new LedColor(
            (byte)Math.Round(Red + ((other.Red - Red) * t)),
            (byte)Math.Round(Green + ((other.Green - Green) * t)),
            (byte)Math.Round(Blue + ((other.Blue - Blue) * t)));
    }

    // Scales a color by brightness (0..1). This produces the actual PWM "duty" color.
    public LedColor Scale(double factor)
    {
        var t = Clamp(factor, 0.0, 1.0);
        return new LedColor(
            (byte)Math.Round(Red * t),
            (byte)Math.Round(Green * t),
            (byte)Math.Round(Blue * t));
    }

    // Value equality: two colors are equal if all channels match.
    public bool Equals(LedColor other)
    {
        return Red == other.Red && Green == other.Green && Blue == other.Blue;
    }

    // Override Equals/GetHashCode so the struct behaves correctly in collections/comparisons.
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

    // Operator overloads delegate to Equals for natural == / != usage.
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

// Immutable snapshot of the lamp's computed output at a moment in time.
// Returned by the schedule evaluator and consumed by both GUI and firmware.
public readonly struct LampOutput
{
    public LampOutput(double brightness, LampState state, LedColor color, LedColor duty)
    {
        Brightness = brightness; // 0.0..1.0 logical brightness
        State = state;           // which phase of the schedule we are in
        Color = color;           // the (unscaled) target color for this phase
        Duty = duty;             // color scaled by brightness; what the LEDs actually emit
    }

    public double Brightness { get; }
    public LampState State { get; }
    public LedColor Color { get; }
    public LedColor Duty { get; }
}

// Core domain model: describes a full sunrise cycle and can evaluate the lamp output
// for any time of day. Pure logic (no I/O) so it can be unit-tested and shared.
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
        // Normalize/clamp on construction so every instance is always valid.
        WakeTime = NormalizeTimeOfDay(wakeTime);
        FadeIn = ClampDuration(fadeIn);
        StayOn = ClampDuration(stayOn);
        FadeOut = ClampDuration(fadeOut);
        FadeInColor = fadeInColor;
        PeakColor = peakColor;
        FadeOutColor = fadeOutColor;
    }

    // Convenience overload that uses the default color palette.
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

    // Immutable schedule parameters (when to wake, how long each phase lasts, colors).
    public TimeSpan WakeTime { get; }
    public TimeSpan FadeIn { get; }
    public TimeSpan StayOn { get; }
    public TimeSpan FadeOut { get; }
    public LedColor FadeInColor { get; }
    public LedColor PeakColor { get; }
    public LedColor FadeOutColor { get; }

    // Default warm-sunrise palette shared by firmware, simulator, and UI.
    public static LedColor DefaultFadeInColor => new LedColor(255, 90, 20);
    public static LedColor DefaultPeakColor => new LedColor(255, 200, 170);
    public static LedColor DefaultFadeOutColor => new LedColor(255, 40, 0);

    // A sensible default schedule (06:30, 30m fade in, 12h on, 30m fade out).
    public static SunriseSchedule Default => new(
        new TimeSpan(6, 30, 0),
        TimeSpan.FromMinutes(30),
        TimeSpan.FromHours(12),
        TimeSpan.FromMinutes(30));

    // Evaluate the schedule for a given time: returns brightness/state/color/duty.
    // This is the single source of truth for lamp behavior (used by firmware + simulator + graph).
    public LampOutput Evaluate(TimeSpan timeOfDay)
    {
        var now = NormalizeTimeOfDay(timeOfDay);

        // Compute time elapsed since today's (or yesterday's) wake time, wrapping over midnight.
        var sinceWake = now - WakeTime;
        if (sinceWake < TimeSpan.Zero)
        {
            sinceWake += ProtocolConstants.Day;
        }

        // Phase 1: fade in from 0 -> full brightness, blending fade-in color to peak color.
        if (FadeIn > TimeSpan.Zero && sinceWake < FadeIn)
        {
            var progress = sinceWake.TotalSeconds / FadeIn.TotalSeconds;
            var color = FadeInColor.Lerp(PeakColor, progress);
            return new LampOutput(progress, LampState.FadingIn, color, color.Scale(progress));
        }

        // Phase 2: hold at full brightness/peak color for the configured duration.
        var onEnd = FadeIn + StayOn;
        if (sinceWake < onEnd)
        {
            return new LampOutput(1.0, LampState.On, PeakColor, PeakColor);
        }

        // Phase 3: fade out from full -> 0, blending peak color to fade-out color.
        var fadeOutEnd = onEnd + FadeOut;
        if (FadeOut > TimeSpan.Zero && sinceWake < fadeOutEnd)
        {
            var progress = (sinceWake - onEnd).TotalSeconds / FadeOut.TotalSeconds;
            var brightness = 1.0 - progress;
            var color = PeakColor.Lerp(FadeOutColor, progress);
            return new LampOutput(brightness, LampState.FadingOut, color, color.Scale(brightness));
        }

        // Outside all active phases: lamp is off (duty black = LEDs emit nothing).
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

    // Wrap any TimeSpan into the [0, 24h) range (handles negative/overflow values).
    public static TimeSpan NormalizeTimeOfDay(TimeSpan value)
    {
        var ticks = value.Ticks % ProtocolConstants.Day.Ticks;
        if (ticks < 0)
        {
            ticks += ProtocolConstants.Day.Ticks;
        }

        return TimeSpan.FromTicks(ticks);
    }

    // Clamp a duration into the representable protocol range (0 .. MaximumDurationSeconds).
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

// Parsed representation of a 'C' (config) frame sent from GUI -> device.
public sealed class ConfigPacket
{
    public ConfigPacket(TimeSpan currentTime, SunriseSchedule schedule, int checksum)
    {
        CurrentTime = currentTime; // device clock to set
        Schedule = schedule;       // full schedule to apply
        Checksum = checksum;       // validated checksum from the frame
    }

    public TimeSpan CurrentTime { get; }
    public SunriseSchedule Schedule { get; }
    public int Checksum { get; }
}

// Parsed representation of a 'T' (telemetry) frame sent from device -> GUI.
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

    // Convenience: brightness as 0.0..1.0 for code that prefers a ratio.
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

// Stateless codec: builds and parses the ASCII wire protocol with a checksum.
// Static because it holds no state; all info flows through arguments/return values.
public static class SunriseLampProtocol
{
    // Simple additive checksum (mod 1000) over the payload to detect corruption/typos.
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

    // Serialize a config frame: marker + 'C' + fixed-width fields + checksum + CRLF.
    // D3 here refers to A 3 digit, zero padded decimal, not to digital io 3 
    public static string BuildConfig(TimeSpan currentTime, SunriseSchedule schedule)
    {
        var payload = new StringBuilder(ProtocolConstants.ConfigPayloadLength);
        payload.Append(ProtocolConstants.StartMarker);
        payload.Append('C');
        payload.Append(FormatTimeOfDay(currentTime));           // HHMMSS
        payload.Append(FormatHourMinute(schedule.WakeTime));    // HHMM
        payload.Append(FormatDurationSeconds(schedule.FadeIn));
        payload.Append(FormatDurationSeconds(schedule.StayOn));
        payload.Append(FormatDurationSeconds(schedule.FadeOut));
        payload.Append(FormatColor(schedule.FadeInColor));      // RRGGBB as 9 digits
        payload.Append(FormatColor(schedule.PeakColor));
        payload.Append(FormatColor(schedule.FadeOutColor));

        var checksum = ComputeChecksum(payload.ToString());
        payload.Append(checksum.ToString("D3", CultureInfo.InvariantCulture));
        payload.Append("\r\n");

        return payload.ToString();
    }

    // Serialize a telemetry frame: marker + 'T' + time + brightness% + state + duty + checksum.
    // D3 refers to a 3 digit , zero-padded decimal number, not the I/O pin. 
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

    // Parse/validate a config frame. Uses Try* pattern (bool + out packet + out error)
    // so callers can handle bad input without exceptions.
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

        // Strict fixed-length/marker/type checks reject malformed frames early.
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

    // Parse/validate a telemetry frame (device -> GUI). Mirrors TryParseConfig.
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

// Streaming framer: accumulates incoming text and extracts complete, valid config frames.
// Needed because transport chunks may split/join frames arbitrarily.
public sealed class ConfigFramer
{
    private readonly StringBuilder _buffer = new StringBuilder();

    // Clear buffered bytes (e.g. on new connection) to avoid mixing old/new data.
    public void Reset()
    {
        _buffer.Clear();
    }

    // Append new text and return any complete packets found; parse errors are reported via 'errors'.
    public IReadOnlyList<ConfigPacket> Append(string text, List<string>? errors)
    {
        if (!string.IsNullOrEmpty(text))
        {
            _buffer.Append(text);
        }

        var packets = new List<ConfigPacket>();

        // Repeatedly try to locate a start marker and parse a fixed-length frame.
        while (true)
        {
            var current = _buffer.ToString();
            var startIndex = current.IndexOf(ProtocolConstants.StartMarker, StringComparison.Ordinal);

            // No marker: keep only a tiny tail in case a marker is split across chunks.
            if (startIndex < 0)
            {
                if (_buffer.Length > 2)
                {
                    _buffer.Remove(0, _buffer.Length - 2);
                }

                break;
            }

            // Discard garbage before the marker.
            if (startIndex > 0)
            {
                _buffer.Remove(0, startIndex);
                current = _buffer.ToString();
            }

            // Wait for more data if a full frame hasn't arrived yet.
            if (current.Length < ProtocolConstants.ConfigFrameLength)
            {
                break;
            }

            // Try to parse one candidate frame; on failure drop one char and resync.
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

        // Safety valve: prevent unbounded buffer growth on continuous garbage.
        if (_buffer.Length > 4096)
        {
            _buffer.Clear();
        }

        return packets;
    }
}

// Streaming framer for telemetry: splits incoming text into CRLF-delimited lines.
// The GUI feeds raw transport bytes (as text) in here, then parses each line as telemetry.
public sealed class TelemetryFramer
{
    private readonly StringBuilder _buffer = new StringBuilder();

    public void Reset()
    {
        _buffer.Clear();
    }

    // Append text and return any complete newline-terminated lines (without line endings).
    public IReadOnlyList<string> Append(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return Array.Empty<string>();
        }

        _buffer.Append(text);
        var lines = new List<string>();

        // Extract all complete lines currently buffered.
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

        // Safety valve against runaway buffering.
        if (_buffer.Length > 4096)
        {
            _buffer.Clear();
        }

        return lines;
    }
}
