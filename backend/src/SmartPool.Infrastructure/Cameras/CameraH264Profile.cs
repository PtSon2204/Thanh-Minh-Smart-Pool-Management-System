using SIPSorcery.Net;
using System.Globalization;
using System.Text.RegularExpressions;

namespace SmartPool.Infrastructure.Cameras;

internal static class CameraH264Profile
{
    public static string? GetProfileLevelId(byte[] frame)
    {
        foreach (var nal in H264Packetiser.ParseNals(frame))
            if (nal.NAL.Length >= 4 && (nal.NAL[0] & 31) == 7)
                return Convert.ToHexString(nal.NAL.AsSpan(1, 3)).ToLowerInvariant();
        return null;
    }

    public static bool CanPassthrough(byte[] frame) => TryGetLevel(GetProfileLevelId(frame), out var level) && level <= 40;

    // Only constrained-baseline streams are sent unchanged. Other profiles still use the encoder.
    public static bool TryGetLevel(string? profile, out byte level)
    {
        level = 0;
        if (profile?.Length != 6 || !uint.TryParse(profile, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)) return false;
        var flags = (byte)(value >> 8);
        level = (byte)value;
        return value >> 16 == 66 && (flags & 0x4f) == 0x40 && !(level == 11 && (flags & 0x10) != 0)
            && level is 10 or 11 or 12 or 13 or 20 or 21 or 22 or 30 or 31 or 32 or 40 or 41 or 42 or 50 or 51 or 52;
    }

    public static bool CanReceive(string sdp, string sourceProfile)
    {
        if (!TryGetLevel(sourceProfile, out var required)) return false;
        var payloads = Regex.Matches(sdp, @"^a=rtpmap:(\d+) H264/90000\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)
            .Select(m => m.Groups[1].Value).ToHashSet();
        foreach (Match line in Regex.Matches(sdp, @"^a=fmtp:(\d+) ([^\r\n]+)", RegexOptions.Multiline | RegexOptions.IgnoreCase))
        {
            if (!payloads.Contains(line.Groups[1].Value)) continue;
            var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var valid = true;
            foreach (var part in line.Groups[2].Value.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var pair = part.Split('=', 2, StringSplitOptions.TrimEntries);
                if (pair.Length != 2 || !parameters.TryAdd(pair[0], pair[1])) { valid = false; break; }
            }
            if (!valid || parameters.GetValueOrDefault("packetization-mode") != "1" ||
                !TryGetLevel(parameters.GetValueOrDefault("profile-level-id"), out var receive)) continue;
            // RFC 6184: a higher receive level needs both level asymmetry and a declared max-recv-level.
            if (parameters.GetValueOrDefault("level-asymmetry-allowed") == "1" &&
                parameters.TryGetValue("max-recv-level", out var maximum) && maximum.Length == 4 &&
                TryGetLevel("42" + maximum, out var higher) && higher > receive) receive = higher;
            if (receive >= required) return true;
        }
        return false;
    }
}
