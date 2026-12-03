// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text.Json;
using System.Text.Json.Serialization;

namespace RetroForge.Core.Project;

/// <summary>Reads and writes .rfproj files (indented JSON, enums as strings).</summary>
public static class ProjectSerializer
{
    public const string FileExtension = ".rfproj";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static string Serialize(RfProject project) =>
        JsonSerializer.Serialize(project, Options) + "\n";

    public static RfProject Deserialize(string json)
    {
        var project = JsonSerializer.Deserialize<RfProject>(json, Options)
            ?? throw new InvalidDataException("Project file is empty.");
        if (project.SchemaVersion > RfProject.CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Project schema version {project.SchemaVersion} is newer than this editor supports " +
                $"({RfProject.CurrentSchemaVersion}).");
        }
        project.SchemaVersion = RfProject.CurrentSchemaVersion;
        return project;
    }

    public static RfProject Load(string path) => Deserialize(File.ReadAllText(path));

    public static void Save(RfProject project, string path) =>
        File.WriteAllText(path, Serialize(project));
}
