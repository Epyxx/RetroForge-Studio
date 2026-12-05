// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Text;

namespace RetroForge.Core.Project;

/// <summary>Creates a new project by copying a template folder (templates/&lt;name&gt;/).</summary>
public static class ProjectTemplate
{
    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase) { "build", "obj", ".git" };

    /// <summary>
    /// Copies the folder of <paramref name="templateProjectFile"/> next to <paramref name="targetProjectFile"/>
    /// (which must not contain a project yet), renames the project file and sets name and ROM title.
    /// </summary>
    public static ProjectFolder Create(string templateProjectFile, string targetProjectFile, string name)
    {
        var sourceRoot = Path.GetDirectoryName(Path.GetFullPath(templateProjectFile))!;
        var targetFile = Path.GetFullPath(targetProjectFile);
        var targetRoot = Path.GetDirectoryName(targetFile)!;
        if (Directory.Exists(targetRoot) &&
            Directory.EnumerateFiles(targetRoot, "*" + ProjectSerializer.FileExtension).Any())
        {
            throw new IOException($"{targetRoot} already contains a project.");
        }
        if (IsInside(targetRoot, sourceRoot))
        {
            throw new IOException("A project cannot be created inside its template.");
        }

        CopyFolder(sourceRoot, targetRoot, skipProjectFiles: true);
        var folder = ProjectFolder.Load(templateProjectFile);
        var created = new ProjectFolder(targetFile, folder.Project);
        foreach (var (key, tileset) in folder.Tilesets)
        {
            created.Tilesets[key] = tileset;
        }
        foreach (var (key, map) in folder.Maps)
        {
            created.Maps[key] = map;
        }
        created.System = folder.System;
        created.Audio = folder.Audio;
        created.Database = folder.Database;
        foreach (var (key, song) in folder.Songs)
        {
            created.Songs[key] = song;
        }
        foreach (var (key, effect) in folder.SoundEffects)
        {
            created.SoundEffects[key] = effect;
        }
        created.Project.Name = name;
        created.Project.Header.Title = RomTitle(name);
        created.Save();
        return created;
    }

    /// <summary>Upper-case ASCII title, at most 21 characters (header field $FFC0).</summary>
    public static string RomTitle(string name)
    {
        var title = new StringBuilder();
        foreach (var c in name.ToUpperInvariant())
        {
            if (title.Length == 21)
            {
                break;
            }
            title.Append(c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or ' ' or '-' or '!' or '.' ? c : ' ');
        }
        var result = title.ToString().Trim();
        return result.Length == 0 ? "NEW GAME" : result;
    }

    private static void CopyFolder(string source, string target, bool skipProjectFiles)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source))
        {
            if (skipProjectFiles && file.EndsWith(ProjectSerializer.FileExtension, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), overwrite: false);
        }
        foreach (var directory in Directory.GetDirectories(source))
        {
            if (!SkippedFolders.Contains(Path.GetFileName(directory)))
            {
                CopyFolder(directory, Path.Combine(target, Path.GetFileName(directory)), skipProjectFiles: false);
            }
        }
    }

    private static bool IsInside(string path, string folder)
    {
        var relative = Path.GetRelativePath(folder, path);
        return relative == "." || (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative));
    }
}
