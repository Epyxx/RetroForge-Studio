// SPDX-FileCopyrightText: 2026 Epyx
// SPDX-License-Identifier: GPL-3.0-or-later

namespace RetroForge.Compiler.Build;

public enum BuildSeverity
{
    Info,
    Warning,
    Error,
}

public sealed record BuildMessage(BuildSeverity Severity, string Text)
{
    public override string ToString() => Severity switch
    {
        BuildSeverity.Error => $"error: {Text}",
        BuildSeverity.Warning => $"warning: {Text}",
        _ => Text,
    };
}

/// <summary>Collects build messages and forwards them to an optional live listener.</summary>
public sealed class BuildLog
{
    private readonly List<BuildMessage> _messages = [];
    private readonly Action<BuildMessage>? _listener;

    public BuildLog(Action<BuildMessage>? listener = null) => _listener = listener;

    public IReadOnlyList<BuildMessage> Messages => _messages;

    public bool HasErrors => _messages.Any(m => m.Severity == BuildSeverity.Error);

    public void Info(string text) => Add(new BuildMessage(BuildSeverity.Info, text));

    public void Warning(string text) => Add(new BuildMessage(BuildSeverity.Warning, text));

    public void Error(string text) => Add(new BuildMessage(BuildSeverity.Error, text));

    private void Add(BuildMessage message)
    {
        lock (_messages)
        {
            _messages.Add(message);
        }
        _listener?.Invoke(message);
    }
}
