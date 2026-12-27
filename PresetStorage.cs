using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;

namespace GPoseCam;

public sealed class PresetStorage
{
    private readonly string _presetsDir;
    private static readonly JsonSerializerSettings JsonSettings = new()
    {
        Formatting = Formatting.Indented,
    };

    public string PresetsDirectory => _presetsDir;

    public PresetStorage(string configDirectory)
    {
        _presetsDir = Path.Combine(configDirectory, "presets");
        Directory.CreateDirectory(_presetsDir);
    }

    public List<string> ListPresetNames()
    {
        if (!Directory.Exists(_presetsDir))
            return new();

        return Directory.GetFiles(_presetsDir, "*.json")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList()!;
    }

    public void SavePreset(string name, CameraTrack track)
    {
        var safeName = SanitizeFileName(name);
        if (string.IsNullOrWhiteSpace(safeName))
            safeName = "preset";

        track.Name = safeName;
        var path = Path.Combine(_presetsDir, safeName + ".json");
        var json = JsonConvert.SerializeObject(track, JsonSettings);
        File.WriteAllText(path, json);
    }

    public CameraTrack? LoadPreset(string name)
    {
        var path = Path.Combine(_presetsDir, SanitizeFileName(name) + ".json");
        if (!File.Exists(path))
            return null;

        var json = File.ReadAllText(path);
        var track = JsonConvert.DeserializeObject<CameraTrack>(json);
        if (track != null)
        {
            track.EnsureActorTracksInitialized();
            track.SortKeyframes();
        }
        return track;
    }

    public void DeletePreset(string name)
    {
        var path = Path.Combine(_presetsDir, SanitizeFileName(name) + ".json");
        if (File.Exists(path))
            File.Delete(path);
    }

    public static string SerializeToJson(CameraTrack track)
        => JsonConvert.SerializeObject(track, JsonSettings);

    public static CameraTrack? DeserializeFromJson(string json)
    {
        var track = JsonConvert.DeserializeObject<CameraTrack>(json);
        if (track != null)
        {
            track.EnsureActorTracksInitialized();
            track.SortKeyframes();
        }
        return track;
    }

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Trim().Where(c => !invalid.Contains(c)).ToArray());
        return cleaned;
    }
}
