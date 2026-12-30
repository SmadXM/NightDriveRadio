using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NightDriveRadio;

/// <summary>A user-entered station address; this type never discovers or opens streams.</summary>
public sealed record StationSetting(string Title, string Url);

/// <summary>Local, versioned user preferences. Loading does not modify any file.</summary>
public sealed class RadioSettings
{
    private const int CurrentVersion = 1;
    private const int EqualizerBandCount = 10;
    private const int MaxLocalFiles = 500;
    private const int MaxStations = 100;
    private const int MaxFavorites = MaxLocalFiles + MaxStations;
    private const int MaxQueue = MaxLocalFiles + MaxStations;
    private const int MaxPathLength = 1024;
    private const int MaxUrlLength = 2048;
    private const int MaxTitleLength = 120;
    private const long MaxFileBytes = 8L * 1024 * 1024;

    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        MaxDepth = 16
    };
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".wma", ".m4a", ".aac", ".flac", ".ogg", ".opus", ".aif", ".aiff", ".m4b"
    };
    private static readonly HashSet<string> CredentialQueryKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "token", "access_token", "refresh_token", "oauth_token", "auth", "authorization",
        "api_key", "apikey", "secret", "password", "passwd", "signature", "sig",
        "x-amz-credential", "x-amz-security-token", "x-amz-signature"
    };

    public int Version { get; set; } = CurrentVersion;
    public double Volume { get; set; } = .35;
    public double RainIntensity { get; set; } = .4;
    public string SceneId { get; set; } = "rain-city";
    public double TrafficVolume { get; set; } = .18;
    public double RainSoundVolume { get; set; } = .5;

    /// <summary>Gain in dB at 31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 Hz; bounded to ±6 dB.</summary>
    [JsonConverter(typeof(EqualizerGainsConverter))]
    public double[] EqualizerGains { get; set; } = new double[EqualizerBandCount];
    public bool Wipers { get; set; }
    public bool Compact { get; set; }
    public bool Shuffle { get; set; }
    public string RepeatMode { get; set; } = "off";
    public List<string> LocalFiles { get; set; } = new();
    public List<StationSetting> Stations { get; set; } = new();
    public HashSet<string> Favorites { get; set; } = new(StringComparer.Ordinal);
    public List<string> QueueOrder { get; set; } = new();

    public static RadioSettings Load()
    {
        lock (Gate)
        {
            try
            {
                var directory = GetStoreDirectory();
                // Reading never creates a directory, writes settings, checks a media
                // path's existence, opens audio, or contacts a station.
                return directory is null
                    ? new RadioSettings()
                    : ReadValidFile(Path.Combine(directory, "settings.json")) ?? new RadioSettings();
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                return new RadioSettings();
            }
        }
    }

    /// <summary>
    /// Saves a sanitized snapshot by atomically installing a flushed, same-directory
    /// temporary file. The previous readable version is kept as settings.json.bak;
    /// corrupt/unknown previous content is preserved in a unique recovery file.
    /// </summary>
    public bool Save()
    {
        lock (Gate)
        {
            string? ownedTemp = null;
            try
            {
                var snapshot = Sanitize(this);
                var directory = GetStoreDirectory();
                if (directory is null) return false;
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, "settings.json");
                var temp = Path.Combine(directory, $".settings-{Guid.NewGuid():N}.tmp");

                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write,
                           FileShare.None, 4096, FileOptions.WriteThrough))
                {
                    ownedTemp = temp;
                    JsonSerializer.Serialize(stream, snapshot, Options);
                    if (stream.Length > MaxFileBytes) return false;
                    stream.Flush(flushToDisk: true);
                }

                if (File.Exists(path))
                {
                    var backup = ReadValidFile(path) is not null
                        ? Path.Combine(directory, "settings.json.bak")
                        : Path.Combine(directory, $"settings.recovery-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.json");
                    File.Replace(temp, path, backup);
                }
                else
                {
                    File.Move(temp, path); // Never overwrite a file created concurrently.
                }

                ownedTemp = null;
                return true;
            }
            catch (Exception ex) when (IsRecoverable(ex))
            {
                return false;
            }
            finally
            {
                if (ownedTemp is not null)
                {
                    try { File.Delete(ownedTemp); }
                    catch (Exception ex) when (IsRecoverable(ex)) { /* Only our temporary file. */ }
                }
            }
        }
    }

    private static string? GetStoreDirectory()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return string.IsNullOrWhiteSpace(local) ? null : Path.Combine(local, "NightDriveRadio");
    }

    private static RadioSettings? ReadValidFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (stream.Length <= 0 || stream.Length > MaxFileBytes) return null;
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 16 });
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;

            // Permit an unversioned early prototype's flat JSON, but reject unknown or
            // duplicate explicit versions. Guard very large arrays before deserialization.
            var seenVersion = false;
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Name.Equals("version", StringComparison.OrdinalIgnoreCase))
                {
                    if (seenVersion || property.Value.ValueKind != JsonValueKind.Number
                        || !property.Value.TryGetInt32(out var version) || version != CurrentVersion)
                        return null;
                    seenVersion = true;
                }

                if (property.Value.ValueKind != JsonValueKind.Array) continue;
                if (property.Name.Equals("localFiles", StringComparison.OrdinalIgnoreCase)
                    && property.Value.GetArrayLength() > MaxLocalFiles * 8) return null;
                if (property.Name.Equals("stations", StringComparison.OrdinalIgnoreCase)
                    && property.Value.GetArrayLength() > MaxStations * 8) return null;
                if (property.Name.Equals("favorites", StringComparison.OrdinalIgnoreCase)
                    && property.Value.GetArrayLength() > MaxFavorites * 8) return null;
                if (property.Name.Equals("queueOrder", StringComparison.OrdinalIgnoreCase)
                    && property.Value.GetArrayLength() > MaxQueue * 8) return null;
            }

            var settings = document.RootElement.Deserialize<RadioSettings>(Options);
            return settings is null ? null : Sanitize(settings);
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            return null;
        }
    }

    private static RadioSettings Sanitize(RadioSettings input)
    {
        var result = new RadioSettings
        {
            Volume = Clamp01(input.Volume, .35),
            RainIntensity = Clamp01(input.RainIntensity, .4),
            SceneId = input.SceneId is "rain-city" or "dry-ring" or "snow-quarter"
                ? input.SceneId : "rain-city",
            TrafficVolume = Clamp01(input.TrafficVolume, .18),
            RainSoundVolume = Clamp01(input.RainSoundVolume, .5),
            EqualizerGains = SanitizeEqualizerGains(input.EqualizerGains),
            Wipers = input.Wipers,
            Compact = input.Compact,
            Shuffle = input.Shuffle,
            RepeatMode = NormalizeRepeatMode(input.RepeatMode)
        };

        // Windows local paths are compared case-insensitively. Preserve the spelling
        // used by the first playlist entry so that favorite keys match the actual source.
        var localByPath = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawPath in input.LocalFiles ?? new List<string>())
        {
            if (result.LocalFiles.Count == MaxLocalFiles) break;
            if (TryNormalizeLocalFile(rawPath, out var path) && localByPath.TryAdd(path, path))
                result.LocalFiles.Add(path);
        }

        // HTTP URL paths can be case-sensitive; normalized URLs use ordinal comparison.
        var stationUrls = new HashSet<string>(StringComparer.Ordinal);
        foreach (var station in input.Stations ?? new List<StationSetting>())
        {
            if (result.Stations.Count == MaxStations) break;
            if (station is null || !TryNormalizeStationUrl(station.Url, out var uri)
                || !stationUrls.Add(uri)) continue;
            var title = CleanTitle(station.Title, new Uri(uri, UriKind.Absolute).Host);
            result.Stations.Add(new StationSetting(title, uri));
        }

        // Queue/favorite references must resolve to a source that is actually in the
        // sanitized playlist. Local aliases converge on the first retained path spelling;
        // normalized URL keys keep their case-sensitive path and query semantics.
        string? ResolveKnownSource(string? source)
        {
            if (TryNormalizeLocalFile(source, out var path)
                && localByPath.TryGetValue(path, out var existing)) return existing;
            if (TryNormalizeStationUrl(source, out var url) && stationUrls.Contains(url)) return url;
            return null;
        }

        // Old v1 JSON has no queue order: append locals followed by stations. For a
        // partial/newer order, keep the first occurrence and append missing valid items.
        var seenQueue = new HashSet<string>(StringComparer.Ordinal);
        void AddQueued(string source)
        {
            if (result.QueueOrder.Count < MaxQueue && seenQueue.Add(source))
                result.QueueOrder.Add(source);
        }
        foreach (var source in input.QueueOrder ?? new List<string>())
        {
            if (result.QueueOrder.Count == MaxQueue) break;
            var known = ResolveKnownSource(source);
            if (known is not null) AddQueued(known);
        }
        foreach (var source in result.LocalFiles) AddQueued(source);
        foreach (var station in result.Stations) AddQueued(station.Url);

        // A removed source must not leave a dangling favorite behind.
        foreach (var source in input.Favorites ?? new HashSet<string>())
        {
            if (result.Favorites.Count == MaxFavorites) break;
            var known = ResolveKnownSource(source);
            if (known is not null) result.Favorites.Add(known);
        }
        return result;
    }

    internal static string NormalizeRepeatMode(string? mode) => mode is "all" or "one" ? mode : "off";

    private static double ClampGain(double value)
        => double.IsFinite(value) ? Math.Clamp(value, -6.0, 6.0) : 0.0;

    private static double[] SanitizeEqualizerGains(double[]? gains)
    {
        var result = new double[EqualizerBandCount];
        if (gains is null) return result;
        for (var i = 0; i < Math.Min(gains.Length, result.Length); i++)
            result[i] = ClampGain(gains[i]);
        return result;
    }

    // Isolate damaged EQ data from otherwise readable v1 settings. Consume excess
    // values without allocating a proportional array; malformed slots become 0 dB.
    public sealed class EqualizerGainsConverter : JsonConverter<double[]>
    {
        public override double[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var result = new double[EqualizerBandCount];
            if (reader.TokenType != JsonTokenType.StartArray)
            {
                reader.Skip();
                return result;
            }

            var index = 0;
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
            {
                if (index < result.Length)
                {
                    if (reader.TokenType == JsonTokenType.Number && reader.TryGetDouble(out var value))
                        result[index] = ClampGain(value);
                    index++;
                }
                reader.Skip();
            }
            return result;
        }

        public override void Write(Utf8JsonWriter writer, double[] value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            foreach (var gain in SanitizeEqualizerGains(value)) writer.WriteNumberValue(gain);
            writer.WriteEndArray();
        }
    }

    private static double Clamp01(double value, double fallback)
        => double.IsFinite(value) ? Math.Clamp(value, 0, 1) : fallback;

    private static string CleanTitle(string? title, string fallback)
    {
        var text = string.IsNullOrWhiteSpace(title)
            ? fallback : new string(title.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(text)) text = fallback;
        if (text.Length > MaxTitleLength)
        {
            text = text[..MaxTitleLength];
            if (char.IsHighSurrogate(text[^1])) text = text[..^1];
        }
        return text;
    }

    /// <summary>
    /// Pure syntactic validation. Never probes the filesystem or resolves a UNC share.
    /// Rejects device aliases and alternate data streams; only fully qualified local
    /// drive paths with allowlisted audio extensions are retained.
    /// </summary>
    internal static bool TryNormalizeLocalFile(string? raw, out string path)
    {
        path = "";
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > MaxPathLength) return false;
        var trimmed = raw.Trim();
        if (trimmed.Length < 4 || !char.IsAsciiLetter(trimmed[0]) || trimmed[1] != ':'
            || trimmed[2] is not ('\\' or '/') || !Path.IsPathFullyQualified(trimmed))
            return false;
        if (trimmed.Skip(2).Any(c => char.IsControl(c) || c is ':' or '"' or '<' or '>' or '|' or '?' or '*'))
            return false;

        try
        {
            var full = Path.GetFullPath(trimmed);
            if (full.Length > MaxPathLength || !AudioExtensions.Contains(Path.GetExtension(full)))
                return false;

            // Reject DOS device aliases, even with an extension (e.g. NUL.mp3).
            foreach (var segment in full[3..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (segment.EndsWith(' ') || segment.EndsWith('.')) return false;
                var stem = segment.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
                if (stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
                    || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal)
                        || stem.StartsWith("LPT", StringComparison.Ordinal))
                        && (stem[3] is >= '1' and <= '9' or '¹' or '²' or '³')))
                    return false;
            }

            path = full;
            return true;
        }
        catch (Exception ex) when (IsRecoverable(ex))
        {
            return false;
        }
    }

    /// <summary>
    /// Accepts only syntactically valid HTTP(S) addresses manually supplied by the user.
    /// No network request or DNS resolution is made. Do not retain URL userinfo or
    /// obvious authorization query secrets in this plaintext settings file.
    /// </summary>
    internal static bool TryNormalizeStationUrl(string? raw, out string url)
    {
        url = "";
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > MaxUrlLength) return false;
        var trimmed = raw.Trim();
        if (trimmed.Any(char.IsControl) || !Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https") || !uri.IsWellFormedOriginalString()
            || uri.HostNameType == UriHostNameType.Unknown || string.IsNullOrEmpty(uri.Host)
            || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment))
            return false;

        try
        {
            foreach (var pair in uri.Query.TrimStart('?').Split(['&', ';'], StringSplitOptions.RemoveEmptyEntries))
            {
                var equals = pair.IndexOf('=');
                var rawKey = equals >= 0 ? pair[..equals] : pair;
                var key = Uri.UnescapeDataString(rawKey).Trim();
                if (CredentialQueryKeys.Contains(key)) return false;
            }
            var normalized = uri.AbsoluteUri;
            if (normalized.Length > MaxUrlLength) return false;
            url = normalized;
            return true;
        }
        catch (Exception ex) when (IsRecoverable(ex) || ex is FormatException)
        {
            return false;
        }
    }

    private static bool IsRecoverable(Exception ex)
        => ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException
            or ArgumentException or InvalidOperationException or System.Security.SecurityException;
}
