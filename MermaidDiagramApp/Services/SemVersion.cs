using System;
using System.Globalization;

namespace MermaidDiagramApp.Services;

/// <summary>
/// A semantic version (major.minor.patch[-prerelease][+build]) with SemVer 2.0 precedence:
/// a leading "v" is accepted ("v1.3.1"), missing minor/patch parts are 0 ("1.4" = "1.4.0"),
/// a fourth numeric part (assembly-style "1.3.0.0") is ignored, build metadata is ignored, and a
/// pre-release sorts before its release ("1.4.0-beta.1" &lt; "1.4.0").
/// </summary>
public readonly struct SemVersion : IComparable<SemVersion>, IEquatable<SemVersion>
{
    public SemVersion(int major, int minor, int patch, string? preRelease = null)
    {
        if (major < 0) throw new ArgumentOutOfRangeException(nameof(major));
        if (minor < 0) throw new ArgumentOutOfRangeException(nameof(minor));
        if (patch < 0) throw new ArgumentOutOfRangeException(nameof(patch));
        Major = major;
        Minor = minor;
        Patch = patch;
        PreRelease = string.IsNullOrWhiteSpace(preRelease) ? string.Empty : preRelease.Trim();
    }

    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }

    /// <summary>Pre-release identifiers ("beta.1"); empty for a release.</summary>
    public string PreRelease { get; }

    public bool IsPreRelease => !string.IsNullOrEmpty(PreRelease);

    public static bool TryParse(string? text, out SemVersion version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var value = text.Trim();
        if (value.StartsWith("v", StringComparison.OrdinalIgnoreCase)) value = value.Substring(1);

        var plus = value.IndexOf('+');
        if (plus >= 0) value = value.Substring(0, plus);

        string? preRelease = null;
        var dash = value.IndexOf('-');
        if (dash >= 0)
        {
            preRelease = value.Substring(dash + 1);
            value = value.Substring(0, dash);
            if (preRelease.Length == 0 || !IsValidPreRelease(preRelease)) return false;
        }

        var parts = value.Split('.');
        if (parts.Length is < 1 or > 4) return false;

        var numbers = new int[3];
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0 || !int.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                return false;
            }
            if (i < 3) numbers[i] = number;
        }

        version = new SemVersion(numbers[0], numbers[1], numbers[2], preRelease);
        return true;
    }

    public static SemVersion Parse(string text) =>
        TryParse(text, out var version) ? version : throw new FormatException($"'{text}' is not a valid version.");

    /// <summary>Compares two version strings; unparsable versions sort lowest. Never throws.</summary>
    public static int Compare(string? left, string? right)
    {
        var leftOk = TryParse(left, out var l);
        var rightOk = TryParse(right, out var r);
        if (!leftOk || !rightOk) return leftOk.CompareTo(rightOk);
        return l.CompareTo(r);
    }

    public int CompareTo(SemVersion other)
    {
        var result = Major.CompareTo(other.Major);
        if (result != 0) return result;
        result = Minor.CompareTo(other.Minor);
        if (result != 0) return result;
        result = Patch.CompareTo(other.Patch);
        if (result != 0) return result;

        // A release has higher precedence than any of its pre-releases
        if (!IsPreRelease && !other.IsPreRelease) return 0;
        if (!IsPreRelease) return 1;
        if (!other.IsPreRelease) return -1;

        var mine = PreRelease.Split('.');
        var theirs = other.PreRelease.Split('.');
        for (var i = 0; i < System.Math.Min(mine.Length, theirs.Length); i++)
        {
            var mineNumeric = int.TryParse(mine[i], NumberStyles.None, CultureInfo.InvariantCulture, out var a);
            var theirsNumeric = int.TryParse(theirs[i], NumberStyles.None, CultureInfo.InvariantCulture, out var b);

            if (mineNumeric && theirsNumeric) result = a.CompareTo(b);
            else if (mineNumeric) result = -1;          // numeric identifiers sort before alphanumeric
            else if (theirsNumeric) result = 1;
            else result = string.CompareOrdinal(mine[i], theirs[i]);

            if (result != 0) return System.Math.Sign(result);
        }
        return mine.Length.CompareTo(theirs.Length);
    }

    public bool Equals(SemVersion other) => CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is SemVersion other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, PreRelease);

    /// <summary>"1.3.0" or "1.4.0-beta.1" (no "v").</summary>
    public override string ToString() => IsPreRelease ? $"{Major}.{Minor}.{Patch}-{PreRelease}" : $"{Major}.{Minor}.{Patch}";

    public static bool operator ==(SemVersion left, SemVersion right) => left.Equals(right);
    public static bool operator !=(SemVersion left, SemVersion right) => !left.Equals(right);
    public static bool operator <(SemVersion left, SemVersion right) => left.CompareTo(right) < 0;
    public static bool operator >(SemVersion left, SemVersion right) => left.CompareTo(right) > 0;
    public static bool operator <=(SemVersion left, SemVersion right) => left.CompareTo(right) <= 0;
    public static bool operator >=(SemVersion left, SemVersion right) => left.CompareTo(right) >= 0;

    private static bool IsValidPreRelease(string preRelease)
    {
        foreach (var identifier in preRelease.Split('.'))
        {
            if (identifier.Length == 0) return false;
            foreach (var c in identifier)
            {
                if (!(char.IsAsciiLetterOrDigit(c) || c == '-')) return false;
            }
        }
        return true;
    }
}
