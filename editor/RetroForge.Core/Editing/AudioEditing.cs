// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Project;

namespace RetroForge.Core.Editing;

/// <summary>Project-wide changes for the audio editor: names of songs and sound effects and their uses.</summary>
public static class AudioEditing
{
    /// <summary>The first free key of the form prefix001, prefix002, ...</summary>
    public static string NewKey(IEnumerable<string> existing, string prefix)
    {
        var taken = existing.ToHashSet(StringComparer.Ordinal);
        for (var n = 1; ; n++)
        {
            var key = $"{prefix}{n:D3}";
            if (!taken.Contains(key))
            {
                return key;
            }
        }
    }

    /// <summary>Renames a song and every map and event command that plays it.</summary>
    public static void RenameSong(ProjectFolder folder, string oldKey, string newKey)
    {
        Move(folder.Songs, oldKey, newKey);
        foreach (var map in folder.Maps.Values.Where(m => m.Music.Song == oldKey))
        {
            map.Music.Song = newKey;
        }
        foreach (var music in Commands(folder).OfType<PlayMusic>().Where(c => c.Song == oldKey))
        {
            music.Song = newKey;
        }
    }

    /// <summary>Renames a sound effect and every event command and system sound that plays it.</summary>
    public static void RenameEffect(ProjectFolder folder, string oldKey, string newKey)
    {
        Move(folder.SoundEffects, oldKey, newKey);
        foreach (var sound in Commands(folder).OfType<PlaySound>().Where(c => c.Sound == oldKey))
        {
            sound.Sound = newKey;
        }
        var system = folder.Audio.SystemSounds;
        system.Cursor = system.Cursor == oldKey ? newKey : system.Cursor;
        system.Confirm = system.Confirm == oldKey ? newKey : system.Confirm;
        system.Cancel = system.Cancel == oldKey ? newKey : system.Cancel;
    }

    /// <summary>Maps and event commands that play the song.</summary>
    public static int SongUses(ProjectFolder folder, string key) =>
        folder.Maps.Values.Count(m => m.Music.Mode == MapMusicMode.Play && m.Music.Song == key) +
        Commands(folder).OfType<PlayMusic>().Count(c => c.Song == key);

    /// <summary>Event commands and system sounds that play the sound effect.</summary>
    public static int EffectUses(ProjectFolder folder, string key)
    {
        var system = folder.Audio.SystemSounds;
        return Commands(folder).OfType<PlaySound>().Count(c => c.Sound == key) +
               new[] { system.Cursor, system.Confirm, system.Cancel }.Count(s => s == key);
    }

    /// <summary>Every event command of the project, including nested ones.</summary>
    public static IEnumerable<EventCommand> Commands(ProjectFolder folder) =>
        folder.Maps.Values.SelectMany(m => m.Events).SelectMany(e => e.Pages).SelectMany(p => Flatten(p.Commands));

    private static IEnumerable<EventCommand> Flatten(IEnumerable<EventCommand> commands)
    {
        foreach (var command in commands)
        {
            yield return command;
            var nested = command switch
            {
                IfCommand branch => Flatten(branch.Then.Concat(branch.Else ?? [])),
                LoopCommand loop => Flatten(loop.Body),
                ShowChoices choices => Flatten(choices.Options.SelectMany(o => o.Commands)),
                _ => [],
            };
            foreach (var inner in nested)
            {
                yield return inner;
            }
        }
    }

    private static void Move(SortedDictionary<string, string> texts, string oldKey, string newKey)
    {
        if (oldKey == newKey)
        {
            return;
        }
        if (!texts.Remove(oldKey, out var text))
        {
            throw new KeyNotFoundException(oldKey);
        }
        if (!texts.TryAdd(newKey, text))
        {
            texts[oldKey] = text;
            throw new InvalidOperationException($"'{newKey}' exists already.");
        }
    }
}
