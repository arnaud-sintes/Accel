namespace Accel.Settings;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Accel.Metrics;

/// <summary>
/// Persists the last <see cref="ModelCatalog"/> Claude Code listed, so the "Create session" dialog has a
/// real list from the first moment of the next run.
///
/// <para>A cached list does not expire and is not tied to a <c>claude.exe</c>: it is shown until a newer
/// read replaces it (one is made at every start - see <c>ModelCatalogService</c>). Its entries are
/// concrete model ids, so an old list can miss a new model but cannot launch a different one than its
/// label says.</para>
///
/// <para>All reads are defensive: a corrupt, unreadable or older-schema file is the same as none.</para>
/// </summary>
public static class ModelCatalogCache
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// <c>%USERPROFILE%\.claude\accel-model-catalog.json</c> - alongside <c>accel-state.json</c> and
    /// <c>accel-folders.json</c>, the same directory Accel already owns files in.
    /// </summary>
    public static string DefaultPath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".claude",
            "accel-model-catalog.json");

    /// <summary>Reads the cached catalog, or null when there is none that can be used. Never throws.</summary>
    public static ModelCatalog? TryLoad(string? path = null)
    {
        var file = path ?? DefaultPath();
        CachedCatalog? cached;
        try
        {
            if (!File.Exists(file))
            {
                return null;
            }

            cached = JsonSerializer.Deserialize<CachedCatalog>(File.ReadAllText(file), SerializerOptions);
        }
        catch (Exception)
        {
            // Corrupt or unreadable - indistinguishable from absent, and treated the same.
            return null;
        }

        if (cached is null || cached.SchemaVersion != CachedCatalog.CurrentSchemaVersion || cached.Models is null)
        {
            return null;
        }

        var entries = new List<ModelCatalogEntry>(cached.Models.Count);
        foreach (var model in cached.Models)
        {
            if (model is null || !ModelLaunchValue.IsPlausible(model.CliValue))
            {
                continue;
            }

            entries.Add(new ModelCatalogEntry(
                model.CliValue!,
                string.IsNullOrWhiteSpace(model.DisplayName) ? model.CliValue! : model.DisplayName,
                model.Description,
                (IReadOnlyList<string>?)model.EffortTiers ?? Array.Empty<string>(),
                model.Alias));
        }

        return entries.Count == 0
            ? null
            : new ModelCatalog(
                entries,
                ModelCatalogSource.Discovered,
                cached.ClaudeCliVersion,
                cached.DiscoveredAtUtc,
                cached.DefaultModel,
                cached.DefaultEffort);
    }

    /// <summary>
    /// Writes <paramref name="catalog"/> to <paramref name="path"/>. Returns false on any failure - a
    /// cache that cannot be written costs one fallback list at the next start.
    /// </summary>
    public static bool TrySave(ModelCatalog catalog, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);

        var file = path ?? DefaultPath();
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(file));
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var payload = new CachedCatalog
            {
                SchemaVersion = CachedCatalog.CurrentSchemaVersion,
                ClaudeCliVersion = catalog.ClaudeCliVersion,
                DefaultModel = catalog.DefaultModel,
                DefaultEffort = catalog.DefaultEffort,
                DiscoveredAtUtc = catalog.DiscoveredAtUtc,
                Models = new List<CachedModel>(),
            };

            foreach (var entry in catalog.Entries)
            {
                payload.Models.Add(new CachedModel
                {
                    CliValue = entry.CliValue,
                    Alias = entry.Alias,
                    DisplayName = entry.DisplayName,
                    Description = entry.Description,
                    EffortTiers = new List<string>(entry.EffortTiers),
                });
            }

            // Written via a temp file and a move, so a crash mid-write cannot leave a half-file.
            var temp = file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(payload, SerializerOptions));
            File.Move(temp, file, overwrite: true);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>On-disk shape. Versioned so a change to what is recorded invalidates old files.</summary>
    private sealed class CachedCatalog
    {
        // 5: listed by Claude Code's control protocol. Older files held values read off the screen.
        public const int CurrentSchemaVersion = 5;

        public int SchemaVersion { get; set; }

        public string? ClaudeCliVersion { get; set; }

        public string? DefaultModel { get; set; }

        public string? DefaultEffort { get; set; }

        public DateTimeOffset? DiscoveredAtUtc { get; set; }

        public List<CachedModel>? Models { get; set; }
    }

    private sealed class CachedModel
    {
        public string? CliValue { get; set; }

        public string? Alias { get; set; }

        public string? DisplayName { get; set; }

        public string? Description { get; set; }

        public List<string>? EffortTiers { get; set; }
    }
}
