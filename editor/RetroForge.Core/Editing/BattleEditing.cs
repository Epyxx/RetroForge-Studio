// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

using RetroForge.Core.Project;

namespace RetroForge.Core.Editing;

/// <summary>
/// Adding, copying, removing and moving skills, states, enemies and troops. Like actors and items
/// they are numbered by position, so every change of order updates the references inside the
/// database: the skills actors learn, the states skills add and remove, the skills of enemy
/// actions and the enemies of troops. References to a removed entry are dropped.
/// </summary>
public static partial class DatabaseEditing
{
    // --- skills ------------------------------------------------------------------------------

    public static int AddSkill(ProjectFolder folder, Skill? skill = null)
    {
        var db = folder.Database;
        skill ??= new Skill { Name = $"Skill {db.Skills.Count + 1}", Power = 10, AttackInfluence = 2, Variance = 3 };
        skill.Normalize();
        db.Skills.Add(skill);
        return db.Skills.Count;
    }

    public static int CopySkill(ProjectFolder folder, int id)
    {
        var copy = ProjectJson.Clone(folder.Database.Skill(id) ?? throw new ArgumentOutOfRangeException(nameof(id)));
        copy.Name = CopyName(copy.Name);
        return Insert(folder.Database.Skills, id, copy, map => RemapSkills(folder, map));
    }

    public static void RemoveSkill(ProjectFolder folder, int id) => Remove(folder.Database.Skills, id, map => RemapSkills(folder, map));

    public static void MoveSkill(ProjectFolder folder, int from, int to) => Move(folder.Database.Skills, from, to, map => RemapSkills(folder, map));

    /// <summary>Changes the kind of a skill; fields of the old kind are cleared.</summary>
    public static void SetSkillKind(ProjectFolder folder, int id, SkillKind kind)
    {
        var skill = folder.Database.Skill(id) ?? throw new ArgumentOutOfRangeException(nameof(id));
        skill.Kind = kind;
        skill.Normalize();
    }

    private static void RemapSkills(ProjectFolder folder, Func<int, int> map)
    {
        var db = folder.Database;
        foreach (var actor in db.Actors.Where(a => a.Skills is not null))
        {
            actor.Skills = [.. actor.Skills!.Select(l => new LearnedSkill { Level = l.Level, Skill = map(l.Skill) }).Where(l => l.Skill != 0)];
            if (actor.Skills.Count == 0)
            {
                actor.Skills = null;
            }
        }
        foreach (var enemy in db.Enemies)
        {
            foreach (var action in enemy.Actions.Where(a => a.Kind == EnemyActionKind.Skill))
            {
                action.Skill = map(action.Skill);
            }
            enemy.Actions.RemoveAll(a => a.Kind == EnemyActionKind.Skill && a.Skill == 0);
        }
        int Event(int id) => id <= 0 ? id : map(id) is var n && n != 0 ? n : Removed;
        foreach (var command in AudioEditing.Commands(folder))
        {
            switch (command)
            {
                case ChangeSkills c: c.Skill = Event(c.Skill); break;
                case IfCommand { Condition: SkillCondition c }: c.Skill = Event(c.Skill); break;
            }
        }
    }

    // --- states ------------------------------------------------------------------------------

    public static int AddState(ProjectFolder folder, State? state = null)
    {
        var db = folder.Database;
        db.States.Add(state ?? new State { Name = $"State {db.States.Count + 1}" });
        return db.States.Count;
    }

    public static int CopyState(ProjectFolder folder, int id)
    {
        var copy = ProjectJson.Clone(folder.Database.State(id) ?? throw new ArgumentOutOfRangeException(nameof(id)));
        copy.Name = CopyName(copy.Name);
        return Insert(folder.Database.States, id, copy, map => RemapStates(folder, map));
    }

    public static void RemoveState(ProjectFolder folder, int id) => Remove(folder.Database.States, id, map => RemapStates(folder, map));

    public static void MoveState(ProjectFolder folder, int from, int to) => Move(folder.Database.States, from, to, map => RemapStates(folder, map));

    private static void RemapStates(ProjectFolder folder, Func<int, int> map)
    {
        static List<int>? Mapped(List<int>? list, Func<int, int> map) =>
            list?.Select(map).Where(s => s != 0).ToList() is { Count: > 0 } mapped ? mapped : null;
        foreach (var skill in folder.Database.Skills)
        {
            skill.AddStates = Mapped(skill.AddStates, map);
            skill.RemoveStates = Mapped(skill.RemoveStates, map);
        }
        int Event(int id) => id <= 0 ? id : map(id) is var n && n != 0 ? n : Removed;
        foreach (var command in AudioEditing.Commands(folder))
        {
            switch (command)
            {
                case ChangeState c: c.State = Event(c.State); break;
                case ChangeBattlerState c: c.State = Event(c.State); break;
                case IfCommand { Condition: StateCondition c }: c.State = Event(c.State); break;
            }
        }
    }

    // --- enemies -----------------------------------------------------------------------------

    public static int AddEnemy(ProjectFolder folder, Enemy? enemy = null)
    {
        var db = folder.Database;
        db.Enemies.Add(enemy ?? new Enemy { Name = $"Enemy {db.Enemies.Count + 1}" });
        return db.Enemies.Count;
    }

    public static int CopyEnemy(ProjectFolder folder, int id)
    {
        var copy = ProjectJson.Clone(folder.Database.Enemy(id) ?? throw new ArgumentOutOfRangeException(nameof(id)));
        copy.Name = CopyName(copy.Name);
        return Insert(folder.Database.Enemies, id, copy, map => RemapEnemies(folder, map));
    }

    public static void RemoveEnemy(ProjectFolder folder, int id) => Remove(folder.Database.Enemies, id, map => RemapEnemies(folder, map));

    public static void MoveEnemy(ProjectFolder folder, int from, int to) => Move(folder.Database.Enemies, from, to, map => RemapEnemies(folder, map));

    private static void RemapEnemies(ProjectFolder folder, Func<int, int> map)
    {
        foreach (var troop in folder.Database.Troops)
        {
            foreach (var member in troop.Members)
            {
                member.Enemy = map(member.Enemy);
            }
            troop.Members.RemoveAll(m => m.Enemy == 0);
        }
    }

    // --- animations --------------------------------------------------------------------------

    public static int AddAnimation(ProjectFolder folder, BattleAnimation? animation = null)
    {
        var db = folder.Database;
        db.Animations.Add(animation ?? new BattleAnimation { Name = $"Animation {db.Animations.Count + 1}" });
        return db.Animations.Count;
    }

    public static int CopyAnimation(ProjectFolder folder, int id)
    {
        var copy = ProjectJson.Clone(folder.Database.Animation(id) ?? throw new ArgumentOutOfRangeException(nameof(id)));
        copy.Name = CopyName(copy.Name);
        return Insert(folder.Database.Animations, id, copy, map => RemapAnimations(folder, map));
    }

    public static void RemoveAnimation(ProjectFolder folder, int id) => Remove(folder.Database.Animations, id, map => RemapAnimations(folder, map));

    public static void MoveAnimation(ProjectFolder folder, int from, int to) => Move(folder.Database.Animations, from, to, map => RemapAnimations(folder, map));

    /// <summary>Skills, medicine and weapons follow a new numbering; a removed animation becomes none.</summary>
    private static void RemapAnimations(ProjectFolder folder, Func<int, int> map)
    {
        foreach (var skill in folder.Database.Skills.Where(s => s.Animation != 0))
        {
            skill.Animation = map(skill.Animation);
        }
        foreach (var item in folder.Database.Items.Where(i => i.Animation != 0))
        {
            item.Animation = map(item.Animation);
        }
    }

    // --- troops ------------------------------------------------------------------------------

    public static int AddTroop(ProjectFolder folder, Troop? troop = null)
    {
        var db = folder.Database;
        db.Troops.Add(troop ?? new Troop { Name = $"Troop {db.Troops.Count + 1}" });
        return db.Troops.Count;
    }

    public static int CopyTroop(ProjectFolder folder, int id)
    {
        var copy = ProjectJson.Clone(folder.Database.Troop(id) ?? throw new ArgumentOutOfRangeException(nameof(id)));
        copy.Name = CopyName(copy.Name);
        return Insert(folder.Database.Troops, id, copy, map => RemapTroops(folder, map));
    }

    public static void RemoveTroop(ProjectFolder folder, int id) => Remove(folder.Database.Troops, id, map => RemapTroops(folder, map));

    public static void MoveTroop(ProjectFolder folder, int from, int to) => Move(folder.Database.Troops, from, to, map => RemapTroops(folder, map));

    /// <summary>The maps' encounters (a removed troop leaves the list) and Start battle follow a new numbering.</summary>
    private static void RemapTroops(ProjectFolder folder, Func<int, int> map)
    {
        foreach (var gameMap in folder.Maps.Values)
        {
            gameMap.Battle.Troops = [.. gameMap.Battle.Troops.Select(map).Where(t => t != 0)];
        }
        foreach (var command in AudioEditing.Commands(folder).OfType<StartBattle>().Where(b => b.Troop > 0))
        {
            command.Troop = map(command.Troop) is var n && n != 0 ? n : Removed;
        }
    }

    // --- shared ------------------------------------------------------------------------------

    /// <summary>Inserts <paramref name="copy"/> after entry <paramref name="id"/> and returns its id.</summary>
    private static int Insert<T>(List<T> list, int id, T copy, Action<Func<int, int>> remap)
    {
        remap(i => i > id ? i + 1 : i);
        list.Insert(id, copy);
        return id + 1;
    }

    private static void Remove<T>(List<T> list, int id, Action<Func<int, int>> remap)
    {
        if (id < 1 || id > list.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(id));
        }
        list.RemoveAt(id - 1);
        remap(i => i == id ? 0 : i > id ? i - 1 : i);
    }

    private static void Move<T>(List<T> list, int from, int to, Action<Func<int, int>> remap)
    {
        if (from < 1 || from > list.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(from));
        }
        if (to < 1 || to > list.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(to));
        }
        var entry = list[from - 1];
        list.RemoveAt(from - 1);
        list.Insert(to - 1, entry);
        remap(i => Moved(i, from, to));
    }
}
