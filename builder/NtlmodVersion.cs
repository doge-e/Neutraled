// Neutraled.Builder.NtlmodVersion - Semantic Version 2.0.0 and version-range parsing for NTLMOD
// manifests (Task137/138, P3-R1).
//
// Scope:
//   * strict SemVer 2.0.0 parsing (three numeric identifiers of arbitrary size, optional
//     pre-release/build, no leading zeroes in numeric identifiers);
//   * SemVer precedence comparison (build metadata ignored);
//   * a deliberately small range grammar: '*', exact '1.2.3', comparators '>=', '>', '<=', '<', '=',
//     caret '^' and tilde '~' (the latter two accept partial versions), space-separated AND.
//   * OR ('||'), hyphen ranges and comma-separated ranges are NOT supported and are rejected with a
//     stable error instead of being guessed.
//
// Deliberately not decided here: whether the range grammar is final (see NTLMOD_MANIFEST.md D-04),
// npm-style pre-release exclusion rules, and dependency-resolution policy (Task139+).
//
// BCL-only so tools/ntlmod-manifest-test.ps1 can compile this file standalone.

using System.Globalization;
using System.Numerics;

namespace Neutraled.Builder;

/// <summary>A parsed SemVer 2.0.0 version. <see cref="CompareTo"/> implements SemVer precedence (build ignored).</summary>
public readonly struct NtlmodSemVer : IComparable<NtlmodSemVer>, IEquatable<NtlmodSemVer>
{
    /// <summary>
    /// SemVer 2.0.0 has no upper bound on numeric identifiers, so they are stored as
    /// <see cref="BigInteger"/> (P3-R2). Callers that pass <c>int</c> values keep compiling through
    /// the implicit conversion; callers that read the properties must not assume 32-bit range.
    /// </summary>
    public NtlmodSemVer(BigInteger major, BigInteger minor, BigInteger patch, string? preRelease = null, string? build = null)
    {
        Major = major;
        Minor = minor;
        Patch = patch;
        PreRelease = string.IsNullOrEmpty(preRelease) ? null : preRelease;
        Build = string.IsNullOrEmpty(build) ? null : build;
    }

    public BigInteger Major { get; }
    public BigInteger Minor { get; }
    public BigInteger Patch { get; }

    /// <summary>Pre-release text without the leading '-', null when absent.</summary>
    public string? PreRelease { get; }

    /// <summary>Build metadata without the leading '+', null when absent. Never participates in precedence.</summary>
    public string? Build { get; }

    public bool IsPreRelease => PreRelease is not null;

    /// <summary>Parse a strict SemVer 2.0.0 string. Never throws.</summary>
    public static bool TryParse(string? text, out NtlmodSemVer version, out string? error)
    {
        version = default;
        error = null;
        if (string.IsNullOrEmpty(text)) { error = "version is empty"; return false; }
        if (text.Length > 128) { error = "version is longer than 128 characters"; return false; }

        var rest = text;
        string? build = null;
        var plus = rest.IndexOf('+');
        if (plus >= 0)
        {
            build = rest.Substring(plus + 1);
            rest = rest.Substring(0, plus);
            if (!IsValidIdentifierList(build, numericLeadingZeroes: false, out var buildError))
            {
                error = "build metadata is invalid: " + buildError;
                return false;
            }
        }

        string? pre = null;
        var dash = rest.IndexOf('-');
        if (dash >= 0)
        {
            pre = rest.Substring(dash + 1);
            rest = rest.Substring(0, dash);
            if (!IsValidIdentifierList(pre, numericLeadingZeroes: true, out var preError))
            {
                error = "pre-release text is invalid: " + preError;
                return false;
            }
        }

        var parts = rest.Split('.');
        if (parts.Length != 3)
        {
            error = "version must have exactly major.minor.patch";
            return false;
        }

        if (!TryParseNumericIdentifier(parts[0], out var major, out error)
            || !TryParseNumericIdentifier(parts[1], out var minor, out error)
            || !TryParseNumericIdentifier(parts[2], out var patch, out error))
            return false;

        version = new NtlmodSemVer(major, minor, patch, pre, build);
        return true;
    }

    private static bool TryParseNumericIdentifier(string part, out BigInteger value, out string? error)
    {
        value = BigInteger.Zero;
        error = null;
        if (part.Length == 0) { error = "numeric identifier is empty"; return false; }
        if (part.Length > 1 && part[0] == '0') { error = "numeric identifier '" + part + "' has a leading zero"; return false; }
        // SemVer 2.0.0 puts no digit-count limit on numeric identifiers; the 128-character input
        // cap above is the only bound. BigInteger keeps comparison exact and overflow-free.
        foreach (var c in part)
            if (c < '0' || c > '9') { error = "numeric identifier '" + part + "' is not a number"; return false; }
        value = BigInteger.Parse(part, NumberStyles.None, CultureInfo.InvariantCulture);
        return true;
    }

    private static bool IsValidIdentifierList(string text, bool numericLeadingZeroes, out string? error)
    {
        error = null;
        if (text.Length == 0) { error = "identifier list is empty"; return false; }
        foreach (var part in text.Split('.'))
        {
            if (part.Length == 0) { error = "empty identifier"; return false; }
            var allDigits = true;
            foreach (var c in part)
            {
                var ok = (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || c == '-';
                if (!ok) { error = "identifier '" + part + "' contains an illegal character"; return false; }
                if (c < '0' || c > '9') allDigits = false;
            }
            if (numericLeadingZeroes && allDigits && part.Length > 1 && part[0] == '0')
            {
                error = "numeric pre-release identifier '" + part + "' has a leading zero";
                return false;
            }
        }
        return true;
    }

    public int CompareTo(NtlmodSemVer other)
    {
        var c = Major.CompareTo(other.Major);
        if (c != 0) return c;
        c = Minor.CompareTo(other.Minor);
        if (c != 0) return c;
        c = Patch.CompareTo(other.Patch);
        if (c != 0) return c;

        // Pre-release precedence: a version without pre-release is HIGHER than one with it.
        if (PreRelease is null && other.PreRelease is null) return 0;
        if (PreRelease is null) return 1;
        if (other.PreRelease is null) return -1;

        var left = PreRelease.Split('.');
        var right = other.PreRelease.Split('.');
        var count = Math.Min(left.Length, right.Length);
        for (var i = 0; i < count; i++)
        {
            var a = left[i];
            var b = right[i];
            var aNumeric = IsAllDigits(a);
            var bNumeric = IsAllDigits(b);
            if (aNumeric && bNumeric)
            {
                // Compare numerically without overflow: length then ordinal.
                c = a.Length.CompareTo(b.Length);
                if (c != 0) return c;
                c = string.CompareOrdinal(a, b);
                if (c != 0) return c;
            }
            else if (aNumeric) return -1;          // numeric identifiers have lower precedence
            else if (bNumeric) return 1;
            else
            {
                c = string.CompareOrdinal(a, b);
                if (c != 0) return c;
            }
        }
        return left.Length.CompareTo(right.Length);
    }

    private static bool IsAllDigits(string text)
    {
        if (text.Length == 0) return false;
        foreach (var c in text) if (c < '0' || c > '9') return false;
        return true;
    }

    public bool Equals(NtlmodSemVer other) => CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is NtlmodSemVer other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, PreRelease);

    public static bool operator <(NtlmodSemVer left, NtlmodSemVer right) => left.CompareTo(right) < 0;
    public static bool operator >(NtlmodSemVer left, NtlmodSemVer right) => left.CompareTo(right) > 0;
    public static bool operator <=(NtlmodSemVer left, NtlmodSemVer right) => left.CompareTo(right) <= 0;
    public static bool operator >=(NtlmodSemVer left, NtlmodSemVer right) => left.CompareTo(right) >= 0;
    public static bool operator ==(NtlmodSemVer left, NtlmodSemVer right) => left.CompareTo(right) == 0;
    public static bool operator !=(NtlmodSemVer left, NtlmodSemVer right) => left.CompareTo(right) != 0;

    public override string ToString()
    {
        var text = Major.ToString(CultureInfo.InvariantCulture) + "." + Minor.ToString(CultureInfo.InvariantCulture) + "." + Patch.ToString(CultureInfo.InvariantCulture);
        if (PreRelease is not null) text += "-" + PreRelease;
        if (Build is not null) text += "+" + Build;
        return text;
    }
}

/// <summary>A parsed, immutable version range. See the file header for the supported grammar.</summary>
public sealed class NtlmodVersionRange
{
    private readonly List<(string Op, NtlmodSemVer Version)> _comparators;

    private NtlmodVersionRange(string text, List<(string Op, NtlmodSemVer Version)> comparators)
    {
        Text = text;
        _comparators = comparators;
    }

    /// <summary>Normalized text the range was parsed from (single spaces between comparators).</summary>
    public string Text { get; }

    /// <summary>True when the range is the wildcard '*'.</summary>
    public bool IsWildcard => _comparators.Count == 0;

    /// <summary>Parse a range. Never throws.</summary>
    public static bool TryParse(string? text, out NtlmodVersionRange range, out string? error)
    {
        range = null!;
        error = null;
        if (string.IsNullOrWhiteSpace(text)) { error = "version range is empty"; return false; }
        var trimmed = text.Trim();
        if (trimmed.Length > 256) { error = "version range is longer than 256 characters"; return false; }
        if (trimmed.Contains("||", StringComparison.Ordinal)) { error = "'||' (OR) ranges are not supported"; return false; }
        if (trimmed.Contains(',', StringComparison.Ordinal)) { error = "comma-separated ranges are not supported; use spaces"; return false; }
        if (trimmed == "*") { range = new NtlmodVersionRange("*", new List<(string, NtlmodSemVer)>()); return true; }

        var tokens = trimmed.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (tokens.Length == 0 || tokens.Length > 8) { error = "version range must have 1 to 8 comparators"; return false; }

        var comparators = new List<(string, NtlmodSemVer)>();
        foreach (var token in tokens)
        {
            if (!TryParseComparator(token, out var one, out var comparatorError))
            {
                error = comparatorError;
                return false;
            }
            comparators.AddRange(one);
        }

        range = new NtlmodVersionRange(string.Join(" ", tokens), comparators);
        return true;
    }

    private static bool TryParseComparator(string token, out List<(string Op, NtlmodSemVer Version)> comparators, out string? error)
    {
        comparators = new List<(string, NtlmodSemVer)>();
        error = null;
        if (token.Length == 0) { error = "empty comparator"; return false; }

        var op = "";
        var rest = token;
        foreach (var candidate in new[] { ">=", "<=", "^", "~", ">", "<", "=" })
        {
            if (rest.StartsWith(candidate, StringComparison.Ordinal)) { op = candidate; rest = rest.Substring(candidate.Length); break; }
        }
        if (rest.Length == 0) { error = "comparator operator without a version: " + token; return false; }

        if (op is "^" or "~")
        {
            if (!TryParsePartial(rest, out var lower, out var partCount, out error)) return false;
            var upper = op == "~" ? TildeUpper(lower, partCount) : CaretUpper(lower, partCount);
            comparators.Add((">=", lower));
            comparators.Add(("<", upper));
            return true;
        }

        if (!NtlmodSemVer.TryParse(rest, out var version, out error)) return false;
        comparators.Add((op.Length == 0 || op == "=" ? "=" : op, version));
        return true;
    }

    /// <summary>~1 → &lt;2.0.0; ~1.2 / ~1.2.3 → &lt;1.3.0.</summary>
    private static NtlmodSemVer TildeUpper(NtlmodSemVer lower, int partCount)
        => partCount == 1 ? new NtlmodSemVer(lower.Major + 1, 0, 0) : new NtlmodSemVer(lower.Major, lower.Minor + 1, 0);

    /// <summary>^1.2.3 → &lt;2.0.0; ^0.2.3 → &lt;0.3.0; ^0.0.3 → &lt;0.0.4; ^0.2 → &lt;0.3.0; ^0 → &lt;1.0.0.</summary>
    private static NtlmodSemVer CaretUpper(NtlmodSemVer lower, int partCount)
    {
        if (lower.Major > 0) return new NtlmodSemVer(lower.Major + 1, 0, 0);
        if (partCount == 1) return new NtlmodSemVer(1, 0, 0);                       // ^0
        if (partCount == 2 || lower.Minor > 0) return new NtlmodSemVer(0, lower.Minor + 1, 0); // ^0.2 / ^0.2.3
        return new NtlmodSemVer(0, 0, lower.Patch + 1);                              // ^0.0.3
    }

    /// <summary>Partial version for ^ and ~: 1, 1.2, 1.2.3 (pre-release/build only on the full form).</summary>
    private static bool TryParsePartial(string text, out NtlmodSemVer version, out int partCount, out string? error)
    {
        version = default;
        partCount = 0;
        error = null;
        if (NtlmodSemVer.TryParse(text, out version, out _)) { partCount = 3; return true; }

        if (text.IndexOf('-') >= 0 || text.IndexOf('+') >= 0)
        {
            error = "caret/tilde partial versions cannot carry pre-release or build metadata";
            return false;
        }

        var parts = text.Split('.');
        if (parts.Length is < 1 or > 3) { error = "partial version must have 1 to 3 numeric parts"; return false; }
        var numbers = new BigInteger[3];
        for (var i = 0; i < parts.Length; i++)
        {
            if (!TryParseNumericPart(parts[i], out numbers[i], out error)) return false;
        }
        partCount = parts.Length;
        version = new NtlmodSemVer(numbers[0], numbers[1], numbers[2]);
        return true;
    }

    private static bool TryParseNumericPart(string part, out BigInteger value, out string? error)
    {
        value = BigInteger.Zero;
        error = null;
        if (part.Length == 0) { error = "empty numeric part"; return false; }
        if (part.Length > 1 && part[0] == '0') { error = "numeric part '" + part + "' has a leading zero"; return false; }
        // No 9-digit cap: caret/tilde upper bounds must stay exact at arbitrary magnitude.
        foreach (var c in part) if (c < '0' || c > '9') { error = "numeric part '" + part + "' is not a number"; return false; }
        value = BigInteger.Parse(part, NumberStyles.None, CultureInfo.InvariantCulture);
        return true;
    }

    /// <summary>True when <paramref name="version"/> satisfies every comparator (SemVer precedence; build ignored).</summary>
    public bool Allows(NtlmodSemVer version)
    {
        foreach (var (op, bound) in _comparators)
        {
            var c = version.CompareTo(bound);
            var ok = op switch
            {
                ">=" => c >= 0,
                ">" => c > 0,
                "<=" => c <= 0,
                "<" => c < 0,
                "=" => c == 0,
                _ => false,
            };
            if (!ok) return false;
        }
        return true;
    }
}
