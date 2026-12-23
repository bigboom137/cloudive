<img src="assets/icon.svg" width="64" height="64" alt="">

# Cloudive

Tell your PC what to do, and an AI does it with your mouse and keyboard while you watch. It's inspired by OpenAI's Skydive, but it runs on Windows and works with whichever AI you choose.

## Install it

You need Windows 10 (version 2004) or later on a 64-bit PC. Download **CloudiveSetup.exe** from this repository's Releases page and run it.

Windows may say it "protected your PC", because the installer isn't signed with a paid certificate. Choose **More info**, then **Run anyway**.

If you're signed in to Claude Code on this PC, it's ready to use. Otherwise, open Settings and pick an AI. Press **Ctrl+Space** anywhere to talk to Cloudive, or **Ctrl+Shift+Space** to type. Press the same one again to hide it.

| AI | Needs |
| --- | --- |
| Claude (via Claude Code) | [Claude Code](https://claude.com/claude-code), installed and signed in however you like: a Claude plan, an API key or a cloud provider. On a plan, usage counts toward its limits. |
| Claude, OpenAI, Gemini, OpenRouter | An API key. The provider charges for usage, separately from any chat subscription. |
| Ollama | Nothing. It runs on your PC. Settings lists the models you have that can see images and use tools. If it loses track partway through a task, raise the context length in Ollama's settings, because the usual 4k is too short for a long one. |
| Other | The address of any OpenAI-compatible API, such as LM Studio or Groq. |

## Use it

- **Type or talk.** Once the microphone is on, it keeps listening until you turn it off or hide the bar. The first use downloads a speech model: 574 MB if your PC has a good graphics card, or a less accurate 190 MB one if not. You can switch in Settings.
- **It stays small.** Listening, it's a circle at the top of the screen, with a ring that moves with your voice. It widens to show what it's doing. For typing, it's a short bar. Point at the circle for more buttons.
- **Read what it says** in captions at the bottom of the screen, which clicks go straight through. Your own spoken words show there too, so you can see what it heard. To read an answer again, open the **…** menu and choose **Read the last answer**.
- **Move it** by dragging, or pick a position and size in Settings. The captions change size with it.
- **Change course** at any time by sending another message.
- **See what it's doing.** The icon is wind while the AI thinks, a racing cloud while it acts, and the sun when it's your turn. While the AI has the mouse, the pointer turns blue and the edge of the screen glows. It's a daytime sky or a night one, to match Windows, or whichever you pick in Settings.
- **Take over** by using your mouse or keyboard. The AI pauses until you hand back control.
- **Stop** with the stop button, by pressing Esc twice, or by saying "stop".
- **Show me** (in the **…** menu) highlights where to click and leaves the clicking to you.

## What to know before you trust it

- During a task, screenshots of the monitor you're using go to the AI you chose. Close anything private first. Speech is turned into text on your PC, and API keys are encrypted for your Windows account.
- The AI is told to ask before sending, deleting, buying and similar. As a backstop, Cloudive also checks the button about to be clicked and asks if its name matches a list you can edit in Settings. It also asks before running each command in a terminal, but it can't spot a terminal that's built into another app, such as a code editor. Some apps don't tell Windows what their buttons are called, so this can miss things.
- Web pages and emails can contain text written to trick an AI. It's told to ignore such instructions, but no AI does so every time. Watch what it does, and don't use it for banking.
- If Cloudive is ended from Task Manager partway through a task, the pointer can stay blue. Open Cloudive again to put it back.
- It can't control apps running as administrator, or Windows' own permission prompts.

## How it works

It takes a screenshot, asks the model for the next few actions, carries them out, and repeats.

"Claude (via Claude Code)" runs the unmodified copy of Claude Code you installed yourself, with its file and command tools turned off and only Cloudive's mouse and keyboard tools turned on. You sign in inside Claude Code, and Cloudive never sees your login. How you may use a Claude plan is between you and Anthropic: see [their terms](https://code.claude.com/docs/en/legal-and-compliance).

| Folder | What's there |
| --- | --- |
| `src/Cloudive/Agent` | The loop, the instructions given to the model, and the safety checks |
| `src/Cloudive/Providers` | One adapter each for Claude, OpenAI and OpenAI-compatible APIs |
| `src/Cloudive/Native` | Screen capture, mouse and keyboard |
| `src/Cloudive/Voice` | Speech recognition |
| `src/Cloudive/UI` | The bar, the captions, the pointer and Settings |

## Build it

With the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) installed:

```powershell
dotnet publish src/Cloudive -c Release -o publish
.\publish\Cloudive.exe
```

To release a new version, change `Version` in `src/Cloudive/Cloudive.csproj`, describe it in `installer/notes/v<version>.md`, commit, and push a tag such as `v0.2.0`. GitHub tests it, builds the installer and publishes the release.

## Test it

```powershell
dotnet test tests/Cloudive.Tests
```

These do nothing unless you ask for them:

- `CLOUDIVE_PLAN=1` has Claude fill in a drawn form, using a little of your plan's limits. It doesn't touch your screen.
- `CLOUDIVE_RENDER=<folder>` saves pictures of each window. Nothing appears on screen.
- `CLOUDIVE_SPEECH=Standard` or `Best` has a Windows voice read commands to the speech recognition, without playing or recording anything. It downloads the speech model if you don't have it.
- `CLOUDIVE_LIVE=<folder>` runs the real app against a small test window with a scripted model, then presses its shortcuts. **It takes over the mouse and keyboard and turns on the microphone for several seconds, and saves screenshots of your desktop to that folder.** Don't touch anything until it finishes.

## Credits

Cloudive is an independent project. It isn't made or endorsed by Anthropic, OpenAI or Google. The open-source software it includes is listed in [installer/licenses](installer/licenses/THIRD-PARTY-NOTICES.txt).
