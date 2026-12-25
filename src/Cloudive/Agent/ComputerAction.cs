using System.Text.Json;
using System.Text.RegularExpressions;
using Cloudive.Native;

namespace Cloudive.Agent;

public enum ActionKind
{
    Screenshot, Zoom, Click, Drag, Move, MouseDown, MouseUp, CursorPosition,
    Scroll, Type, Key, HoldKey, Wait, PointAt, WaitForUser, Confirm, OpenApp, System,
}

/// <summary>One thing the model asked for. All positions are in screenshot pixels.</summary>
public sealed record ComputerAction(ActionKind Kind)
{
    public MouseButton Button { get; init; } = MouseButton.Left;
    public int Clicks { get; init; } = 1;
    public Px? At { get; init; }
    public Px? From { get; init; }
    public (Px A, Px B)? Region { get; init; }
    /// <summary>Text to type, a key name, a label to show, a question to ask or an app to open, depending on <see cref="Kind"/>.</summary>
    public string Text { get; init; } = "";
    /// <summary>Keys held during a click or scroll, such as "ctrl+shift".</summary>
    public string Modifiers { get; init; } = "";
    /// <summary>For <see cref="ActionKind.Confirm"/>, the button or key that will carry out the approved step.</summary>
    public string Control { get; init; } = "";
    public string Direction { get; init; } = "down";
    public int Amount { get; init; } = 1;
    public double Seconds { get; init; }
    /// <summary>For <see cref="ActionKind.System"/>, what the system is asked to do, and with what.</summary>
    public SystemTool? Tool { get; init; }
    public IReadOnlyDictionary<string, string> Input { get; init; } = new Dictionary<string, string>();

    public bool ChangesThings => Kind is ActionKind.Click or ActionKind.Drag or ActionKind.Move or ActionKind.MouseDown
        or ActionKind.MouseUp or ActionKind.Scroll or ActionKind.Type or ActionKind.Key or ActionKind.HoldKey or ActionKind.OpenApp || Tool is { Changes: true };

    /// <summary>For typing with Tab in it, the same in pieces that each end where one takes the keyboard somewhere else. Otherwise empty.</summary>
    public IReadOnlyList<ComputerAction> AfterTabs => Kind == ActionKind.Type && Device.HasModifiers && Text.Contains('\t')
        ? Regex.Split(Text, @"(?<=\t)(?=[^\t])").Select(piece => this with { Text = piece }).ToList() : [];

    /// <summary>A short status for the bar.</summary>
    public string Status => Kind switch
    {
        ActionKind.Screenshot or ActionKind.Zoom => "Looking",
        ActionKind.Click => Device.ClickStatus(this),
        ActionKind.Drag => Device.Dragging,
        ActionKind.Scroll => "Scrolling",
        ActionKind.Type => "Typing",
        ActionKind.Key or ActionKind.HoldKey => $"Pressing {Text}",
        ActionKind.Wait => "Waiting",
        ActionKind.OpenApp => $"Opening {Text}",
        ActionKind.WaitForUser => "Your turn",
        ActionKind.System => Input.Aggregate(Tool!.Status, (status, given) => status.Replace($"{{{given.Key}}}", Shown(given.Value))),
        _ => "Working",
    };

    /// <summary>Of a web address, where it goes is what matters.</summary>
    private static string Shown(string given) => Uri.TryCreate(given, UriKind.Absolute, out var link) && link.Host.Length > 0 ? link.Host : given;
}

/// <summary>Reads actions out of model-written JSON. Bad input throws <see cref="ArgumentException"/>, and the message goes back to the model.</summary>
public static class ActionParser
{
    /// <summary>Tools with the same name and input for every provider.</summary>
    public static bool IsShared(string tool) => tool is "point_at" or "wait_for_user" or "confirm" || (tool == "open_app" && Device.OpensApps) || Device.Tools.Any(t => t.Name == tool);

    public static ComputerAction Shared(string tool, JsonElement input, Func<double, double, Px> toShot) => tool switch
    {
        "point_at" => new(ActionKind.PointAt) { At = toShot(Number(input, "x"), Number(input, "y")), Text = Text(input, "label") },
        "wait_for_user" => new(ActionKind.WaitForUser),
        "confirm" => new(ActionKind.Confirm) { Text = Text(input, "question"), Control = Text(input, "control") },
        "open_app" when Device.OpensApps => new(ActionKind.OpenApp) { Text = Text(input, "name") },
        _ => Use(Device.Tools.FirstOrDefault(t => t.Name == tool) ?? throw new ArgumentException($"Unknown tool \"{tool}\"."), input),
    };

    public static ComputerAction Use(SystemTool tool, JsonElement input) => new(ActionKind.System) { Tool = tool, Input = tool.Inputs.ToDictionary(i => i.Name, i => Read(i, input)) };

    private static string Read(SystemInput wanted, JsonElement input)
    {
        if (wanted.Whole)
        {
            var number = OptionalNumber(input, wanted.Name);
            if (number is null) return wanted.Otherwise ?? throw Missing(wanted.Name);
            if (number != Math.Floor(number.Value) || Math.Abs(number.Value) > int.MaxValue) throw new ArgumentException($"{wanted.Name} must be a whole number.");
            return ((int)number).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        // Smaller models may give a level as a number.
        var given = input.ValueKind == JsonValueKind.Object && input.TryGetProperty(wanted.Name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString()!.Trim(),
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.True => "on",
            JsonValueKind.False => "off",
            _ => null,
        } : null;
        if (given is null) return wanted.Otherwise ?? throw Missing(wanted.Name);
        if (wanted.Choices.Length == 0) return given;
        return wanted.Choices.FirstOrDefault(c => c.Equals(given, StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException($"{wanted.Name} must be one of {string.Join(", ", wanted.Choices)}.");
    }

    /// <summary>A member of Claude's computer toolset, where the tool name is the action.</summary>
    public static ComputerAction ClaudeMember(string name, JsonElement input) => name switch
    {
        "screenshot" => new(ActionKind.Screenshot),
        "zoom" => new(ActionKind.Zoom) { Region = Pair(input, "region") },
        "left_click" => Click(input, MouseButton.Left, 1),
        "right_click" => Click(input, MouseButton.Right, 1),
        "middle_click" => Click(input, MouseButton.Middle, 1),
        "double_click" => Click(input, MouseButton.Left, 2),
        "triple_click" => Click(input, MouseButton.Left, 3),
        "left_click_drag" => new(ActionKind.Drag)
        {
            From = Point(input, "start_coordinate") ?? throw Missing("start_coordinate"),
            At = Point(input, "coordinate") ?? throw Missing("coordinate"),
            Modifiers = OptionalText(input, "text"),
        },
        "mouse_move" => new(ActionKind.Move) { At = Point(input, "coordinate") ?? throw Missing("coordinate") },
        "left_mouse_down" => new(ActionKind.MouseDown),
        "left_mouse_up" => new(ActionKind.MouseUp),
        "cursor_position" => new(ActionKind.CursorPosition),
        "scroll" => new(ActionKind.Scroll)
        {
            At = Point(input, "coordinate"),
            Direction = Direction(Text(input, "scroll_direction")),
            Amount = (int)Math.Clamp(Number(input, "scroll_amount"), 0, 100),
            Modifiers = OptionalText(input, "text"),
        },
        "type" => new(ActionKind.Type) { Text = Text(input, "text") },
        "key" => new(ActionKind.Key) { Text = Text(input, "text"), Amount = (int)Math.Clamp(OptionalNumber(input, "repeat") ?? 1, 1, 100) },
        "hold_key" => new(ActionKind.HoldKey) { Text = Text(input, "text"), Seconds = Seconds(input, "duration") },
        "wait" => new(ActionKind.Wait) { Seconds = Seconds(input, "duration") },
        _ => throw new ArgumentException($"Unknown computer action \"{name}\"."),
    };

    private static ComputerAction Click(JsonElement input, MouseButton button, int clicks) => new(ActionKind.Click)
    {
        Button = button,
        Clicks = clicks,
        At = Point(input, "coordinate"),
        Modifiers = OptionalText(input, "text"),
    };

    /// <summary>One entry of the "actions" list in the generic computer tool, used by every provider but Claude.</summary>
    public static ComputerAction Generic(JsonElement input, Func<double, double, Px> toShot)
    {
        var name = Text(input, "action");
        Px? At(string x, string y) => OptionalNumber(input, x) is { } px && OptionalNumber(input, y) is { } py ? toShot(px, py) : null;
        Px Need(string x, string y) => At(x, y) ?? throw Missing($"{x} and {y}");

        var modifiers = OptionalText(input, "modifiers");
        return name switch
        {
            "screenshot" => new(ActionKind.Screenshot),
            "zoom" => new(ActionKind.Zoom) { Region = (Need("x", "y"), Need("to_x", "to_y")) },
            "click" or "tap" => new(ActionKind.Click) { At = At("x", "y"), Modifiers = modifiers },
            "double_click" or "double_tap" => new(ActionKind.Click) { Clicks = 2, At = At("x", "y"), Modifiers = modifiers },
            "triple_click" => new(ActionKind.Click) { Clicks = 3, At = At("x", "y"), Modifiers = modifiers },
            "right_click" or "long_press" => new(ActionKind.Click) { Button = MouseButton.Right, At = At("x", "y"), Modifiers = modifiers },
            "move" => new(ActionKind.Move) { At = Need("x", "y") },
            "drag" or "swipe" => new(ActionKind.Drag) { From = Need("x", "y"), At = Need("to_x", "to_y"), Modifiers = modifiers },
            "scroll" => new(ActionKind.Scroll)
            {
                At = At("x", "y"),
                Direction = Direction(OptionalText(input, "direction") is { Length: > 0 } d ? d : "down"),
                Amount = (int)Math.Clamp(OptionalNumber(input, "amount") ?? 3, 0, 100),
                Modifiers = modifiers,
            },
            "type" => new(ActionKind.Type) { Text = Text(input, "text") },
            "key" => new(ActionKind.Key) { Text = Text(input, "text"), Amount = (int)Math.Clamp(OptionalNumber(input, "amount") ?? 1, 1, 100) },
            "wait" => new(ActionKind.Wait) { Seconds = Math.Clamp(OptionalNumber(input, "seconds") ?? 1, 0, 60) },
            _ => throw new ArgumentException($"Unknown computer action \"{name}\"."),
        };
    }

    private static ArgumentException Missing(string name) => new($"Missing {name}.");

    private static string Text(JsonElement input, string name) =>
        input.ValueKind == JsonValueKind.Object && input.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()! : throw Missing(name);

    private static string OptionalText(JsonElement input, string name) =>
        input.ValueKind == JsonValueKind.Object && input.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    private static double Number(JsonElement input, string name) => OptionalNumber(input, name) ?? throw Missing(name);

    private static double? OptionalNumber(JsonElement input, string name)
    {
        if (input.ValueKind != JsonValueKind.Object || !input.TryGetProperty(name, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.Number => v.GetDouble(),
            // Smaller models often quote their numbers.
            JsonValueKind.String when double.TryParse(v.GetString(), System.Globalization.CultureInfo.InvariantCulture, out var d) => d,
            JsonValueKind.Null => null,
            _ => throw new ArgumentException($"{name} must be a number."),
        };
    }

    private static double Seconds(JsonElement input, string name) => Math.Clamp(Number(input, name), 0, 300);

    private static string Direction(string text) => text is "up" or "down" or "left" or "right"
        ? text : throw new ArgumentException($"Unknown direction \"{text}\".");

    private static double[] Numbers(JsonElement v, string name, int count)
    {
        if (v.ValueKind != JsonValueKind.Array || v.GetArrayLength() != count || v.EnumerateArray().Any(e => e.ValueKind != JsonValueKind.Number))
            throw new ArgumentException($"{name} must be a list of {count} numbers.");
        return v.EnumerateArray().Select(e => e.GetDouble()).ToArray();
    }

    private static Px? Point(JsonElement input, string name)
    {
        if (input.ValueKind != JsonValueKind.Object || !input.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        var n = Numbers(v, name, 2);
        return new Px((int)Math.Round(n[0]), (int)Math.Round(n[1]));
    }

    private static (Px, Px) Pair(JsonElement input, string name)
    {
        if (!input.TryGetProperty(name, out var v)) throw Missing(name);
        var n = Numbers(v, name, 4).Select(d => (int)Math.Round(d)).ToArray();
        return (new Px(n[0], n[1]), new Px(n[2], n[3]));
    }
}
