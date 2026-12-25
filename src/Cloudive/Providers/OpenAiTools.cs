using System.Text.Json;
using System.Text.Json.Nodes;
using Cloudive.Agent;
using Cloudive.Native;

namespace Cloudive.Providers;

/// <summary>The function tools offered to every provider except the Claude API, which has its own, and the parsing of calls to them.</summary>
internal static class OpenAiTools
{
    public static List<(string Name, string Description, JsonObject Parameters)> Definitions(CoordinateStyle style, Limits? limits = null)
    {
        if (limits is not null) return limits.Tools.Select(tool => (tool.Name, tool.Description, Parameters(tool))).ToList();
        var where = style == CoordinateStyle.Grid1000
            ? "Positions are on a grid from 0 to 1000 across the screenshot and 0 to 1000 down it, starting at the top left, whatever its real size."
            : "Positions are in pixels of the screenshot, starting at the top left.";

        var action = new JsonObject
        {
            ["action"] = new JsonObject
            {
                ["type"] = "string",
                ["enum"] = new JsonArray(Device.Actions.Select(a => (JsonNode)a).ToArray()),
            },
            ["x"] = Prop("number", $"Horizontal position. For {Device.Drag}, where it starts. For zoom, the left edge."),
            ["y"] = Prop("number", $"Vertical position. For {Device.Drag}, where it starts. For zoom, the top edge."),
            ["to_x"] = Prop("number", $"Where a {Device.Drag} ends, or the right edge of a zoom."),
            ["to_y"] = Prop("number", $"Where a {Device.Drag} ends, or the bottom edge of a zoom."),
            ["text"] = Prop("string", $"What to type, or for key, {Device.KeyHelp}."),
        };
        if (Device.HasModifiers) action["modifiers"] = Prop("string", "Keys to hold during a click, drag or scroll, such as ctrl or ctrl+shift.");
        action["direction"] = new JsonObject { ["type"] = "string", ["enum"] = new JsonArray("up", "down", "left", "right") };
        action["amount"] = Prop("integer", $"{Device.ScrollUnit} to scroll, or times to press a key.");
        action["seconds"] = Prop("number", "How long to wait.");

        List<(string, string, JsonObject)> tools =
        [
            ("computer", Prompts.Computer(where), Schema(new JsonObject
            {
                ["actions"] = new JsonObject
                {
                    ["type"] = "array",
                    ["description"] = "Actions to run in order.",
                    ["items"] = new JsonObject
                    {
                        ["type"] = "object",
                        ["properties"] = action,
                        ["required"] = new JsonArray("action"),
                    },
                },
            })),
            ("point_at", Prompts.PointAt, Schema(new JsonObject
            {
                ["x"] = Prop("number", "Horizontal position."),
                ["y"] = Prop("number", "Vertical position."),
                ["label"] = Prop("string", "A few words saying what to do there."),
            })),
            ("wait_for_user", Prompts.WaitForUser, Schema([])),
            ("confirm", Prompts.Confirm, Schema(new JsonObject
            {
                ["question"] = Prop("string", Prompts.ConfirmQuestion),
                ["control"] = Prop("string", Prompts.ConfirmControl),
            })),
        ];
        if (Device.OpensApps) tools.Add(("open_app", Prompts.OpenApp, Schema(new JsonObject { ["name"] = Prop("string", "The app's name, as it appears under its icon.") })));
        foreach (var tool in Device.Tools) tools.Add((tool.Name, tool.Description, Parameters(tool)));
        return tools;
    }

    internal static JsonObject Parameters(SystemTool tool) => Schema(new JsonObject(tool.Inputs.Select(input =>
    {
        var prop = Prop(input.Type, input.Description);
        if (input.Choices.Length > 0) prop["enum"] = new JsonArray(input.Choices.Select(c => (JsonNode)c).ToArray());
        return KeyValuePair.Create(input.Name, (JsonNode?)prop);
    })));

    private static JsonObject Prop(string type, string description) => new() { ["type"] = type, ["description"] = description };

    private static JsonObject Schema(JsonObject properties) => new()
    {
        ["type"] = "object",
        ["required"] = new JsonArray(properties.Select(p => (JsonNode)p.Key).ToArray()),
        ["properties"] = properties,
    };

    public static ToolCall Parse(string id, string name, string arguments, CoordinateStyle style, (int Width, int Height) shot)
    {
        Px ToShot(double x, double y) => style == CoordinateStyle.Grid1000
            ? new Px((int)Math.Round(x * shot.Width / 1000), (int)Math.Round(y * shot.Height / 1000))
            : new Px((int)Math.Round(x), (int)Math.Round(y));

        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(arguments) ? "{}" : arguments);
            var input = document.RootElement;
            if (ActionParser.IsShared(name)) return new ToolCall(id, name, [ActionParser.Shared(name, input, ToShot)]);
            if (name != "computer") throw new ArgumentException($"Unknown tool \"{name}\".");
            if (input.ValueKind != JsonValueKind.Object || !input.TryGetProperty("actions", out var actions) || actions.ValueKind != JsonValueKind.Array || actions.GetArrayLength() == 0)
                throw new ArgumentException("Missing actions.");
            return new ToolCall(id, name, actions.EnumerateArray().Select(a => ActionParser.Generic(a, ToShot)).ToList());
        }
        catch (JsonException)
        {
            return new ToolCall(id, name, [], "The arguments weren't valid JSON.");
        }
        catch (ArgumentException e)
        {
            return new ToolCall(id, name, [], e.Message);
        }
    }
}
