using System.Runtime.Versioning;
using Android.AccessibilityServices;
using Android.Content;
using Android.Media;
using Android.OS;
using Android.Text;
using Android.Views;
using Android.Views.Accessibility;
using Android.Views.InputMethods;
using Cloudive.Native;
using InputMethod = Android.AccessibilityServices.InputMethod;
using Action = Android.Views.Accessibility.AccessibilityNodeInfo.AccessibilityAction;

namespace Cloudive.Phone;

/// <summary>
/// Types and presses keys. From Android 13 an accessibility service can type like a keyboard does. Before that, all it
/// can do is replace what's in a field, so only a few keys work.
/// </summary>
internal sealed class PhoneKeyboard(AccessibilityService service, ScreenReader reader)
{
    private const string IsPassword = "That's a password field. Ask the user to take over and fill it in.";
    private const string NeedsField = "No text field has focus. Tap one first.";

    private static readonly Dictionary<string, GlobalAction> Buttons = new(StringComparer.OrdinalIgnoreCase)
    {
        ["back"] = GlobalAction.Back, ["go_back"] = GlobalAction.Back, ["escape"] = GlobalAction.Back, ["esc"] = GlobalAction.Back,
        ["home"] = GlobalAction.Home, ["go_home"] = GlobalAction.Home, ["super"] = GlobalAction.Home,
        ["recents"] = GlobalAction.Recents, ["recent_apps"] = GlobalAction.Recents, ["app_switch"] = GlobalAction.Recents, ["overview"] = GlobalAction.Recents,
        ["notifications"] = GlobalAction.Notifications, ["quick_settings"] = GlobalAction.QuickSettings,
    };

    private static readonly Dictionary<ushort, Keycode> Keys = new()
    {
        [0x0D] = Keycode.Enter, [0x08] = Keycode.Del, [0x2E] = Keycode.ForwardDel, [0x09] = Keycode.Tab, [0x20] = Keycode.Space,
        [0x25] = Keycode.DpadLeft, [0x26] = Keycode.DpadUp, [0x27] = Keycode.DpadRight, [0x28] = Keycode.DpadDown,
        [0x23] = Keycode.MoveEnd, [0x24] = Keycode.MoveHome, [0x21] = Keycode.PageUp, [0x22] = Keycode.PageDown,
        [0xBB] = Keycode.Equals, [0xBD] = Keycode.Minus, [0xBC] = Keycode.Comma, [0xBE] = Keycode.Period, [0xBF] = Keycode.Slash,
        [0xDC] = Keycode.Backslash, [0xBA] = Keycode.Semicolon, [0xDE] = Keycode.Apostrophe, [0xC0] = Keycode.Grave, [0xDB] = Keycode.LeftBracket, [0xDD] = Keycode.RightBracket,
    };

    private static readonly Dictionary<ushort, Adjust> Volume = new() { [0xAF] = Adjust.Raise, [0xAE] = Adjust.Lower, [0xAD] = Adjust.ToggleMute };

    /// <summary>Whether this is one of the phone's own buttons, which work in any app.</summary>
    public static bool IsPhoneButton(string key) => Buttons.ContainsKey(Plain(key));

    private static string Plain(string key) => key.Trim().Replace(' ', '_').Replace('-', '_');

    /// <summary>Whether pressing Enter now would send something.</summary>
    public bool EnterSends()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(33)) return false;
        return service.InputMethod is { CurrentInputStarted: true, CurrentInputEditorInfo: { } editor } && ActionOf(editor) == ImeAction.Send;
    }

    public async Task PressAsync(string key, int times, CancellationToken ct)
    {
        if (Buttons.TryGetValue(Plain(key), out var button))
        {
            for (var i = 0; i < times; i++)
            {
                ct.ThrowIfCancellationRequested();
                service.PerformGlobalAction(button);
                // Any sooner, and the next one arrives while the screen is still changing.
                if (times > 1) await Task.Delay(350, ct);
            }
            return;
        }

        var chord = KeyNames.ParseChord(key);
        if (chord is [var only] && Volume.TryGetValue(only, out var change))
        {
            var audio = (AudioManager)service.GetSystemService(Context.AudioService)!;
            try { for (var i = 0; i < times; i++) audio.AdjustSuggestedStreamVolume(change, Android.Media.Stream.NotificationDefault, VolumeNotificationFlags.ShowUi); }
            // Such as muting the phone, which takes a permission.
            catch (Java.Lang.SecurityException e) { throw new ArgumentException($"Android didn't allow that ({e.Message})."); }
            return;
        }

        bool ctrl = chord.Contains((ushort)0x11), shift = chord.Contains((ushort)0x10), alt = chord.Contains((ushort)0x12);
        var main = chord.Where(k => k is not (0x11 or 0x10 or 0x12)).ToArray();
        if (main is not [var code] || !ToKeycode(code, out var keycode)) throw new ArgumentException($"A phone can't press \"{key}\".");

        if (!OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            await EditFieldAsync(key, code, ctrl, times, ct);
            return;
        }
        for (var i = 0; i < times; i++)
        {
            ct.ThrowIfCancellationRequested();
            await PressInFieldAsync(code, keycode, ctrl, shift, alt, ct);
        }
    }

    private static bool HoldsPassword(InputTypes type)
    {
        var variation = type & InputTypes.MaskVariation;
        return (type & InputTypes.MaskClass) switch
        {
            InputTypes.ClassText => variation is InputTypes.TextVariationPassword or InputTypes.TextVariationWebPassword or InputTypes.TextVariationVisiblePassword,
            InputTypes.ClassNumber => variation == InputTypes.NumberVariationPassword,
            _ => false,
        };
    }

    private static bool ToKeycode(ushort code, out Keycode keycode)
    {
        if (code is >= 'A' and <= 'Z') keycode = Keycode.A + (code - 'A');
        else if (code is >= '0' and <= '9') keycode = Keycode.Num0 + (code - '0');
        else return Keys.TryGetValue(code, out keycode);
        return true;
    }

    public async Task TypeAsync(string text, CancellationToken ct)
    {
        var field = reader.FocusedField();
        if (field is { Password: true }) throw new ArgumentException(IsPassword);
        // Enter is a separate key press, so that it can be asked about when it would send something.
        if (field is { MultiLine: false }) text = text.TrimEnd('\r', '\n');
        if (OperatingSystem.IsAndroidVersionAtLeast(33))
        {
            var connection = await ConnectionAsync(ct);
            // Browsers take a while to say what kind of field has focus, but the keyboard is told right away.
            if (service.InputMethod?.CurrentInputEditorInfo is { } editor && HoldsPassword(editor.InputType)) throw new ArgumentException(IsPassword);
            connection.CommitText(text, 1, null);
            // Apps can take a moment to act on it, such as to fill in suggestions.
            await Task.Delay(80, ct);
            return;
        }
        if (field is null) throw new ArgumentException(NeedsField);
        var (before, from, to) = Contents(field);
        await ReplaceAsync(field, before[..from] + text + before[to..], from + text.Length, ct);
    }

    // ----- Android 13 and later

    /// <summary>The field that has focus. Right after a tap, the app can still be getting it ready.</summary>
    [SupportedOSPlatform("android33.0")]
    private async Task<InputMethod.AccessibilityInputConnection> ConnectionAsync(CancellationToken ct)
    {
        for (var i = 0; i < 25; i++)
        {
            if (service.InputMethod is { CurrentInputStarted: true, CurrentInputConnection: { } connection }) return connection;
            await Task.Delay(60, ct);
        }
        throw new ArgumentException(NeedsField);
    }

    [SupportedOSPlatform("android33.0")]
    private async Task PressInFieldAsync(ushort code, Keycode keycode, bool ctrl, bool shift, bool alt, CancellationToken ct)
    {
        var connection = await ConnectionAsync(ct);
        // One letter at a time is still typing.
        if (code is >= '0' and <= 'Z' or 0x20 or >= 0xBA && (!ctrl || code == 'V') && service.InputMethod?.CurrentInputEditorInfo is { } kind && HoldsPassword(kind.InputType)) throw new ArgumentException(IsPassword);
        if (code == 0x0D && !shift && service.InputMethod?.CurrentInputEditorInfo is { } editor && ActionOf(editor) is not (ImeAction.None or ImeAction.ImeNull))
        {
            connection.PerformEditorAction((int)ActionOf(editor));
            return;
        }
        // Fields drawn by an app itself know these, but not always the keys for them.
        int? edit = ctrl && !shift && !alt ? code switch
        {
            'A' => Android.Resource.Id.SelectAll, 'C' => Android.Resource.Id.Copy, 'X' => Android.Resource.Id.Cut, 'V' => Android.Resource.Id.Paste,
            _ => null,
        } : null;
        if (edit is { } id)
        {
            connection.PerformContextMenuAction(id);
            await Task.Delay(60, ct);
            return;
        }

        var meta = (ctrl ? MetaKeyStates.CtrlOn | MetaKeyStates.CtrlLeftOn : 0) | (shift ? MetaKeyStates.ShiftOn | MetaKeyStates.ShiftLeftOn : 0) | (alt ? MetaKeyStates.AltOn | MetaKeyStates.AltLeftOn : 0);
        var now = SystemClock.UptimeMillis();
        connection.SendKeyEvent(new KeyEvent(now, now, KeyEventActions.Down, keycode, 0, meta));
        connection.SendKeyEvent(new KeyEvent(now, SystemClock.UptimeMillis(), KeyEventActions.Up, keycode, 0, meta));
        await Task.Delay(20, ct);
    }

    /// <summary>What the on-screen keyboard's action key does here, or None if it starts a new line.</summary>
    private static ImeAction ActionOf(EditorInfo editor)
    {
        var options = (int)editor.ImeOptions;
        return (options & (int)ImeFlags.NoEnterAction) != 0 ? ImeAction.None : (ImeAction)(options & (int)ImeAction.ImeMaskAction);
    }

    // ----- Android 11 and 12

    private async Task EditFieldAsync(string key, ushort code, bool ctrl, int times, CancellationToken ct)
    {
        var field = reader.FocusedField() ?? throw new ArgumentException(NeedsField);
        // All there is to see of it are dots, and those would take the place of what's in it.
        if (field.Password && !(code == 0x0D && !ctrl)) throw new ArgumentException(IsPassword);
        var (text, from, to) = Contents(field);
        switch (code)
        {
            case 0x0D when !ctrl:
                if (field.MultiLine) await ReplaceAsync(field, text[..from] + new string('\n', times) + text[to..], from + times, ct);
                else field.PerformAction((Android.Views.Accessibility.Action)Action.ActionImeEnter!.Id);
                break;
            case 0x08 when !ctrl:
                // Selected text goes with the first press.
                for (var left = from == to ? times : times - 1; left > 0 && from > 0; left--)
                    from -= from > 1 && char.IsLowSurrogate(text[from - 1]) ? 2 : 1;
                await ReplaceAsync(field, text[..from] + text[to..], from, ct);
                break;
            case 'A' when ctrl: Select(field, 0, text.Length); break;
            case 'C' when ctrl: field.PerformAction(Android.Views.Accessibility.Action.Copy); break;
            case 'X' when ctrl: field.PerformAction(Android.Views.Accessibility.Action.Cut); break;
            case 'V' when ctrl: field.PerformAction(Android.Views.Accessibility.Action.Paste); break;
            default: throw new ArgumentException($"This version of Android can't press \"{key}\" in an app. Only Enter, Backspace, ctrl+a, ctrl+c, ctrl+x and ctrl+v work, besides the phone's own buttons.");
        }
    }

    /// <summary>What's in a field, and which part of it is selected.</summary>
    private static (string Text, int From, int To) Contents(AccessibilityNodeInfo field)
    {
        field.Refresh();
        var text = field.ShowingHintText ? "" : field.Text ?? "";
        int a = field.TextSelectionStart, b = field.TextSelectionEnd;
        // Unknown, so go on from the end.
        if (a < 0 || b < 0 || a > text.Length || b > text.Length) (a, b) = (text.Length, text.Length);
        return (text, Math.Min(a, b), Math.Max(a, b));
    }

    private static async Task ReplaceAsync(AccessibilityNodeInfo field, string text, int cursor, CancellationToken ct)
    {
        var arguments = new Bundle();
        arguments.PutCharSequence(AccessibilityNodeInfo.ActionArgumentSetTextCharsequence, text);
        if (!field.PerformAction(Android.Views.Accessibility.Action.SetText, arguments)) throw new ArgumentException("That field didn't accept the text. Ask the user to type it.");
        // Browsers take a moment, and until then report what was there before.
        for (var i = 0; i < 15 && Contents(field).Text != text; i++) await Task.Delay(40, ct);
        Select(field, cursor, cursor);
    }

    private static void Select(AccessibilityNodeInfo field, int from, int to)
    {
        var arguments = new Bundle();
        arguments.PutInt(AccessibilityNodeInfo.ActionArgumentSelectionStartInt, from);
        arguments.PutInt(AccessibilityNodeInfo.ActionArgumentSelectionEndInt, to);
        field.PerformAction(Android.Views.Accessibility.Action.SetSelection, arguments);
    }
}
