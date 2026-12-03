// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Project;

namespace RetroForge.Tests;

public sealed class ProjectSerializerTests
{
    [Fact]
    public void Round_trip_keeps_all_settings()
    {
        var project = new RfProject
        {
            Name = "Round Trip",
            Header = new HeaderSettings { Title = "RT", Destination = Destination.Europe, Version = 3 },
            Cartridge = new CartridgeSettings { MapMode = MapMode.HiRom, RomSizeKb = 2048, SramSizeKb = 32, Battery = true },
        };

        var json = ProjectSerializer.Serialize(project);
        var loaded = ProjectSerializer.Deserialize(json);

        Assert.Contains("\"mapMode\": \"hiRom\"", json);
        Assert.Contains("\"destination\": \"europe\"", json);
        Assert.Equal(json, ProjectSerializer.Serialize(loaded));
    }

    [Fact]
    public void Newer_schema_is_rejected()
    {
        var json = "{ \"schemaVersion\": 999 }";
        Assert.Throws<InvalidDataException>(() => ProjectSerializer.Deserialize(json));
    }

    [Fact]
    public void Template_project_loads()
    {
        var root = TestPaths.Root;
        var project = ProjectSerializer.Load(Path.Combine(root, "templates", "starter", "Starter.rfproj"));

        Assert.Equal("Starter", project.Name);
        Assert.Equal(MapMode.LoRom, project.Cartridge.MapMode);
    }
}
