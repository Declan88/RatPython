using System.Numerics;
using Rat.Platform;
using Rat.UI;

namespace Rat.Game;

/// <summary>The chat's one-line input: a text input plus Tab (complete), Up/Down (history), and swallowing the text
/// echo of the key that opened it ("/" opens chat with the slash already typed).</summary>
public sealed class ChatInput : TextInput
{
    public Action OnTab;
    public Action<int> OnHistory;
    string _swallow;
    int _swallowFrames;

    /// <summary>Ignores <paramref name="text"/> once if it arrives within the next frame's events: the opening key's
    /// echo, which comes once text input has started (the box opens during the game tick, after that key's events).</summary>
    public void Swallow(string text)
    {
        _swallow = text;
        _swallowFrames = 2;
    }

    public ChatInput(float fontSize) : base("", "", fontSize) { }

    public override bool OnKey(in InputEvent e)
    {
        if (e.Type == InputEventType.Text && _swallow != null)
        {
            var swallow = _swallow;
            _swallow = null;
            if (e.Text == swallow) return true;
        }
        if (e.Type == InputEventType.KeyDown)
            switch (e.Key)
            {
                case Key.Tab when OnTab != null:
                    OnTab();
                    return true;
                case Key.Up when OnHistory != null:
                    OnHistory(1);
                    return true;
                case Key.Down when OnHistory != null:
                    OnHistory(-1);
                    return true;
            }
        return base.OnKey(e);
    }

    protected override void Tick(float dt)
    {
        base.Tick(dt);
        if (_swallowFrames > 0 && --_swallowFrames == 0) _swallow = null;   // the echo comes with the next events, or never
    }
}

/// <summary>
/// In-game text chat (chatbox.py): Enter opens a one-line input and recent lines fade from a short log above it. A
/// line starting with "/" is a command (<see cref="ChatCommands"/>): while typing one, the matching commands (or
/// the command's argument choices) list above the input, and Tab cycles through them. Up/Down recall what was sent
/// before. The box only shows and collects; sending and running are the owner's (<see cref="Send"/>,
/// <see cref="RunCommand"/>).
/// </summary>
public sealed class ChatBox : Panel
{
    public const int LogLines = 8, MaxSuggestions = 6, MaxLength = 200;
    public const float LineHeight = 24, DisplaySeconds = 8, FadeSeconds = 1, Width = 560, LogBottom = 50;

    /// <summary>Sends a chat line from the local player.</summary>
    public Action<string> Send;
    /// <summary>Runs a command line ("/kill bob") and returns the reply to show (null: none).</summary>
    public Func<string, string> RunCommand;
    /// <summary>Who's typing, for commands' argument completions (null: no completions).</summary>
    public Func<ChatCommandContext> CommandContext;
    /// <summary>Whether this player may use commands (otherwise a "/" line is ordinary chat).</summary>
    public Func<bool> IsAdmin = () => true;
    /// <summary>The input opened (true) or closed: the owner frees the cursor and holds gameplay input.</summary>
    public event Action<bool> OpenChanged;

    readonly Panel _log, _suggestions;
    readonly ChatInput _input;
    readonly List<(Label Label, double Start, Vector4 Color)> _lines = new();
    readonly List<string> _history = new();
    double _time;
    string _suggestionKey, _tabPrefix, _historyDraft = "";
    int _tabIndex = -1, _historyPos = -1;

    public ChatBox()
    {
        Name = "chat";
        Anchor = Rat.UI.Anchor.BottomLeft;
        Offset = new Vector2(24, -210);   // well above the health bar
        Size = new Vector2(Width, 0);
        _log = Add(new Panel { Anchor = Rat.UI.Anchor.BottomLeft, Pivot = Rat.UI.Anchor.BottomLeft, Offset = new Vector2(0, -LogBottom), Size = new Vector2(Width, 0) });
        _suggestions = Add(new Panel
        {
            Color = Theme.Card, Visible = false, Anchor = Rat.UI.Anchor.BottomLeft, Pivot = Rat.UI.Anchor.BottomLeft, Offset = new Vector2(0, -48),
            Layout = StackLayout.Vertical, Padding = 10, Spacing = 4, FitContent = true,
        });
        _input = Add(new ChatInput(22)
        {
            Placeholder = "Press Enter to chat, / for commands", Visible = false, MaxLength = MaxLength, Size = new Vector2(Width, 42),
            Anchor = Rat.UI.Anchor.BottomLeft, Pivot = Rat.UI.Anchor.BottomLeft,
        });
        _input.OnSubmit = Submit;
        _input.OnTab = TabComplete;
        _input.OnHistory = HistoryStep;
        _input.OnChange = _ => ResetTabCycle();
    }

    public bool IsOpen { get; private set; }
    public string Text => _input.Text;
    public IReadOnlyList<string> Lines => _lines.Select(l => l.Label.Text).ToList();
    /// <summary>The suggestion list as shown (empty when hidden).</summary>
    public IReadOnlyList<string> Suggestions => _suggestions.Visible ? _suggestions.Children.OfType<Label>().Select(l => l.Text).ToList() : [];

    /// <summary>Opens the input, with <paramref name="initial"/> already typed ("/" for command mode).</summary>
    public void Open(string initial = "")
    {
        if (IsOpen || Manager == null) return;
        IsOpen = true;
        _input.Visible = true;
        _input.SetText(initial, notify: false);
        if (initial.Length > 0) _input.Swallow(initial[^1..]);
        ResetTabCycle();
        _historyPos = -1;
        Manager.SetFocus(_input);
        OpenChanged?.Invoke(true);
    }

    /// <summary>B closes the chat (as Escape does).</summary>
    public override bool OnBack()
    {
        if (!IsOpen) return false;
        Close();
        return true;
    }

    public void Close()
    {
        if (!IsOpen) return;
        IsOpen = false;
        _input.Visible = false;
        _suggestions.Visible = false;
        _suggestionKey = null;
        ResetTabCycle();
        _historyPos = -1;
        if (Manager?.Focus == _input) Manager.SetFocus(null);
        OpenChanged?.Invoke(false);
    }

    /// <summary>Types into the input as the keyboard would (scripted checks).</summary>
    public void Type(string text) => _input.SetText(_input.Text + text);

    /// <summary>Presses Enter on what's typed.</summary>
    public void Submit() => Submit(_input.Text);

    protected override void Tick(float dt)
    {
        base.Tick(dt);
        _time += dt;
        // Escape (the input lets go of focus) or anything else taking focus away closes the chat.
        if (IsOpen && Manager?.Focus != _input) Close();
        if (IsOpen) UpdateSuggestions();
        // The log sits above the suggestions while they show (their size from the last layout; a frame late at worst).
        _log.Offset = new Vector2(0, _suggestions.Visible ? -LogBottom - _suggestions.Rect.H : -LogBottom);
        bool changed = false;
        for (int i = _lines.Count - 1; i >= 0; i--)
        {
            var (label, start, color) = _lines[i];
            double age = _time - start;
            if (age >= DisplaySeconds + FadeSeconds)
            {
                _log.Remove(label);
                _lines.RemoveAt(i);
                changed = true;
                continue;
            }
            float alpha = age > DisplaySeconds ? 1f - (float)((age - DisplaySeconds) / FadeSeconds) : 1f;
            label.Color = color with { W = color.W * alpha };
        }
        if (changed) Reflow();
    }

    // ------------------------------------------------------------------ sending

    void Submit(string text)
    {
        text = text.Trim();
        Close();
        if (text.Length == 0) return;
        if (_history.Count == 0 || _history[^1] != text) _history.Add(text);
        if (text.StartsWith('/') && IsAdmin())
        {
            if (RunCommand?.Invoke(text) is { Length: > 0 } reply) PushSystem(reply);
            return;
        }
        Send?.Invoke(text);
    }

    // ------------------------------------------------------------------ completion

    /// <summary>What to suggest for <paramref name="text"/>: commands by name while the name is being typed, then the
    /// command's argument choices (the whole rest of the line filters them: names have spaces).</summary>
    (bool Commands, List<ChatCommand> Matches, List<string> Arguments)? SuggestionsFor(string text)
    {
        if (!text.StartsWith('/') || !IsAdmin()) return null;
        var body = text[1..];
        int space = body.IndexOf(' ');
        if (space < 0)
            return (true, ChatCommands.All.Where(c => c.Name.StartsWith(body, StringComparison.OrdinalIgnoreCase)).ToList(), null);
        if (ChatCommands.Find(body[..space]) is not { Completions: { } source } || CommandContext?.Invoke() is not { } context) return null;
        var typed = body[(space + 1)..];
        return (false, null, source(context).Where(n => n.StartsWith(typed, StringComparison.OrdinalIgnoreCase)).ToList());
    }

    void ResetTabCycle()
    {
        _tabPrefix = null;
        _tabIndex = -1;
    }

    /// <summary>Each Tab takes the next match for what was typed (wrapping), until an edit starts over. A single
    /// command match completes with its space, and the next Tab moves on to its argument.</summary>
    void TabComplete()
    {
        _tabPrefix ??= _input.Text;
        if (SuggestionsFor(_tabPrefix) is not { } s) return;
        int count = s.Commands ? s.Matches.Count : s.Arguments.Count;
        if (count == 0) return;
        _tabIndex = (_tabIndex + 1) % count;
        string applied;
        if (s.Commands)
        {
            applied = $"/{s.Matches[_tabIndex].Name} ";
            if (count == 1) ResetTabCycleTo(applied);
        }
        else
            applied = $"/{_tabPrefix[1..].Split(' ', 2)[0]} {s.Arguments[_tabIndex]}";
        _input.SetText(applied, notify: false);
    }

    void ResetTabCycleTo(string prefix)
    {
        _tabPrefix = prefix;
        _tabIndex = -1;
    }

    /// <summary>Up (+1) recalls older lines, Down (-1) newer; past the newest, what was being typed comes back.</summary>
    void HistoryStep(int direction)
    {
        if (_history.Count == 0) return;
        if (_historyPos == -1)
        {
            if (direction < 0) return;
            _historyDraft = _input.Text;
        }
        int next = _historyPos + direction;
        if (next < -1 || next >= _history.Count) return;
        _historyPos = next;
        _input.SetText(next == -1 ? _historyDraft : _history[^(next + 1)], notify: false);
        ResetTabCycle();
    }

    void UpdateSuggestions()
    {
        if (SuggestionsFor(_input.Text) is not { } s)
        {
            _suggestions.Visible = false;
            _suggestionKey = null;
            return;
        }
        var names = s.Commands ? s.Matches.Take(MaxSuggestions).Select(c => c.Name).ToList() : s.Arguments.Take(MaxSuggestions).ToList();
        var key = (s.Commands ? "c:" : "a:") + string.Join('\n', names);
        _suggestions.Visible = true;
        if (key == _suggestionKey) return;
        _suggestionKey = key;
        _suggestions.ClearChildren();
        if (names.Count == 0)
        {
            _suggestions.Add(new Label(s.Commands ? "No matching commands" : "No matches", 18) { Color = Theme.Muted });
            return;
        }
        for (int i = 0; i < names.Count; i++)
        {
            var color = i == 0 ? Theme.Accent : Theme.Text;
            if (s.Commands)
            {
                var command = s.Matches[i];
                _suggestions.Add(new Label(command.Usage, 18) { Color = color });
                _suggestions.Add(new Label(command.Help, 15) { Color = Theme.Muted, Offset = new Vector2(14, 0) });
            }
            else _suggestions.Add(new Label(names[i], 18) { Color = color });
        }
    }

    // ------------------------------------------------------------------ log

    public void PushMessage(string sender, string text, bool mine) => PushLine($"{sender}: {text}", mine ? Theme.Accent : Theme.Text);

    public void PushSystem(string text) => PushLine(text, Theme.Warn);

    void PushLine(string text, Vector4 color)
    {
        var label = _log.Add(new Label(text, 20) { Color = color, Anchor = Rat.UI.Anchor.BottomLeft, Pivot = Rat.UI.Anchor.BottomLeft });
        _lines.Add((label, _time, color));
        while (_lines.Count > LogLines)
        {
            _log.Remove(_lines[0].Label);
            _lines.RemoveAt(0);
        }
        Reflow();
    }

    /// <summary>Newest at the bottom, just above the input.</summary>
    void Reflow()
    {
        for (int i = 0; i < _lines.Count; i++) _lines[i].Label.Offset = new Vector2(0, -(_lines.Count - 1 - i) * LineHeight);
    }
}
