<img src="assets/icon.svg" width="64" height="64" alt="">

# Cloudive

Tell your PC what to do, and an AI does it with your mouse and keyboard while you watch. It's inspired by OpenAI's Skydive, but it runs on Windows, and on Ubuntu with Hyprland, and works with whichever AI you choose.

## Install it

**On Windows,** you need Windows 10 (version 2004) or later on a 64-bit PC. Download **CloudiveSetup.exe** from this repository's Releases page and run it.

Windows may say it "protected your PC", because the installer isn't signed with a paid certificate. Choose **More info**, then **Run anyway**.

**On Ubuntu,** you need version 26.04 or later on a 64-bit Intel or AMD PC, and [Hyprland](https://hypr.land). Cloudive doesn't work under GNOME, which is the desktop Ubuntu starts with. Download **Cloudive-Linux-amd64.deb** from the Releases page, and install it from the folder it's in:

```bash
sudo apt install ./Cloudive-Linux-amd64.deb
```

Then open Cloudive from your app launcher, or run `cloudive`. There's more about it [below](#on-ubuntu).

If you're signed in to Claude Code on this PC, it's ready to use. Otherwise, open Settings and pick an AI. Press **Ctrl+Space** anywhere to talk to Cloudive, or **Ctrl+Shift+Space** to type. Press the same one again to hide it.

| AI | Needs |
| --- | --- |
| Claude (via Claude Code) | [Claude Code](https://claude.com/claude-code), installed and signed in however you like: a Claude plan, an API key or a cloud provider. On a plan, usage counts toward its limits. |
| Claude, OpenAI, Gemini, OpenRouter | An API key. The provider charges for usage, separately from any chat subscription. |
| Ollama | Nothing. It runs on your PC. Settings lists the models you have that can see images and use tools. If it loses track partway through a task, raise the context length in Ollama's settings, because the usual 4k is too short for a long one. |
| Other | The address of any OpenAI-compatible API, such as LM Studio or Groq. |

## On Ubuntu

If you don't have Hyprland yet, `apt` installs it along with Cloudive. Choose it on the sign-in screen, before you enter your password. If you built Hyprland yourself, add `--no-install-recommends` to the command above, so that you don't get Ubuntu's as well. You then also need the packages `pipewire-pulse` for the microphone and `speech-dispatcher` to hear answers read out loud, if you don't have them yet.

**Shortcuts.** Ctrl+Space and Ctrl+Shift+Space work by themselves, unless your Hyprland settings already use them for something else. Cloudive tells you if they do. You can choose others in the **General** tab of Settings, or leave them empty there and bind your own keys. In `hyprland.conf`, that's:

```
bind = SUPER, A, exec, cloudive talk
bind = SUPER SHIFT, A, exec, cloudive type
```

From version 0.55, Hyprland's settings can also be in `hyprland.lua`, and from 0.57 they have to be. There, it's:

```lua
hl.bind("SUPER + A", hl.dsp.exec_cmd("cloudive talk"))
hl.bind("SUPER + SHIFT + A", hl.dsp.exec_cmd("cloudive type"))
```

`cloudive --help` lists what else you can bind.

**Starting it when you sign in.** If you have the package `uwsm` and chose **Hyprland (uwsm-managed)** on the sign-in screen, there's a switch for this in the **General** tab of Settings. Otherwise, add a line to your Hyprland settings. In `hyprland.conf`:

```
exec-once = cloudive background
```

Or in `hyprland.lua`:

```lua
hl.on("hyprland.start", function() hl.exec_cmd("cloudive background") end)
```

**What's different from Windows:**

- Whatever Cloudive has on the screen, such as its bar and captions, blinks for a moment when it takes a screenshot. Hyprland can't leave windows out of the picture, so Cloudive has to hide them.
- The pointer doesn't turn blue while the AI has the mouse. The edge of the screen still glows.
- There's no icon next to the clock. To quit, choose **Quit Cloudive** in the **…** menu, or run `cloudive quit`.
- Answers are read out loud with the voice chosen in Speech Dispatcher, which is the one screen readers use.
- API keys are encrypted with a key that's in a file only you can read. That doesn't protect them from other programs you run.

To update it, quit Cloudive, then download the new version and install it the same way. To remove it, run `sudo apt remove cloudive`.

## On your phone

Cloudive for Android works on the phone's own screen: tell it what to do, and it taps, swipes and types for you. It needs Android 11 or later on a 64-bit phone.

1. On the phone, download **Cloudive-Android.apk** from this repository's Releases page and open it. Android asks you to allow installs from wherever you opened it.
2. Open Cloudive and follow its steps to turn it on: in Accessibility settings, choose **Cloudive**, tap the words **Cloudive shortcut**, allow it, and tick **Volume keys** (hold both) or **Accessibility gesture** (swipe up with two fingers). That's both what lets Cloudive see and touch the screen, and how you open it. The switch beside those words gives you Android's floating button instead, which never leaves your screen.

   If Android says the setting is restricted, or that the app was denied access, tap **App info** in Cloudive, then **⋮** and **Allow restricted settings**, and try again.
3. Pick an AI in the settings' **AI** tab, and save. **Claude (through your PC)** uses the Claude Code on your PC, so the phone needs no key. The others need an API key, or the address of a computer running Ollama.

To connect it to your PC, open Settings in Cloudive on the PC, go to the **Phone** tab and choose **Connect a phone**. Enter the address and code it shows into the phone. From then on:

- The PC has to be on, awake, and running Cloudive. It won't go to sleep in the middle of a task.
- Both have to be on the same network. Away from home, a VPN such as [Tailscale](https://tailscale.com) on both works too.
- If Windows asks whether Cloudive may use the network, allow it. On Ubuntu, if you've turned on a firewall, let port 47860 through.
- If the two lose each other between messages, the next one connects again, and Claude is told what was said.
- The connection is encrypted, and each end checks that it has the right one. A connected phone can use Claude Code, web search included, but it can't see or control the PC or its files. Remove a lost phone from the same place.

To open it by holding the power button, make it your phone's digital assistant: in Cloudive's settings, in the **General** tab under **Power button**, tap **Choose the digital assistant** and pick Cloudive. It takes the place of the one you have now, such as Gemini. If holding the button still does something else, look for the power or side button in your phone's settings. Cloudive has to be turned on in Accessibility settings for this too.

**On the lock screen,** holding the power button opens a small panel for questions, web searches (with Claude through your PC), timers, alarms, volume, the flashlight, music and the like. The accessibility shortcut does too, if your phone allows it there. It can't see or touch the screen, open apps, or get at your chats, standing instructions or anything else on the phone, and what's asked there is forgotten when the panel closes or the screen goes off. If Cloudive opens in Live, it does here too, and there's a button for Live in the panel. **Unlock for everything else** goes on with your question once the phone is unlocked. Anyone holding your phone can use this, and it counts toward your plan or API usage. To have it ask to unlock first instead, turn off **Answer without unlocking** in the **General** tab of its settings.

Cloudive stays off your screen until you use the shortcut or hold the power button. A panel then comes up to type or talk to it. A tap beside it, pulling it down, going back or doing the same again closes it. In Cloudive's settings, you can have it open listening, in Circle to search or in Live instead of ready to type. During a task, a small strip at the top shows what it's doing, with a stop button. Tap the strip to send another message, or drag it up or down to move it. Touch the screen anywhere else to take over. When it finishes, the panel opens with its answer, to read, copy or reply to. While the microphone is on, that's shown in red, in the panel and in the strip. Tap it there to mute it. The microphone stays on during a task, so that you can add something or say stop, and turns itself off after 20 seconds of quiet. In the **Voice** tab, you can choose how long that is, or have it stop after one task. Speech is recognized by the phone's own service, which may send it to the company that provides it, usually Google.

For timers, alarms, volume, the flashlight, music and similar, it asks Android or your clock app directly, so nothing has to be opened or tapped. To let it do the same for brightness, auto-rotate, Do Not Disturb and silent, allow them in the **Tasks** tab of its settings, under **Phone controls**. Without that, it uses the screen for those.

The buttons in the panel do more. **New chat** comes first, and **More** shows the ones that don't fit in the first row:

- **Circle** freezes the screen. Circle, underline or tap something, and drag the corners to adjust. You don't need the button when the panel opens to type or listen: just draw on the screen above it. You'll be drawing on the screen as it was when the panel opened. Then ask about it, translate it, copy its text or open it in Google Lens. To start it from anywhere, add its tile to Quick Settings.
- **Live** is a spoken conversation. Cloudive answers out loud with your phone's own voice, and then listens again. All there is to it is a ball of light at the top of the screen, and a small pill at the bottom with a microphone button and a keyboard button. While you talk, veils of light open around the ball, further the louder you are, and the pill grows to show what it hears you say. While it thinks, two streaks of light circle around the ball, and the pill says what it's doing. While it talks, the pill grows to show captions, which light up word by word as it says them, and stay for a few seconds after that. Tap the light to interrupt it. While it talks it can't hear you. Tap the microphone, or the light while it's listening, to turn the microphone off. The button turns from red to crossed out, and it stays off until you tap again. To end it, go back, pull the pill down or say "stop". It also ends after a minute without a word. In the **Voice** tab of the settings, you can have it not show your words, only show its answers, or let you interrupt it by talking, which works best with headphones. It can also mute itself after each answer or when nobody talks for a while, pause your music for as long as it's open, talk faster or slower, and wait longer before it ends.
- **Another microphone** can be chosen in the **Voice** tab of the settings, such as a headset's, on Android 13 or later. Not every phone's speech recognition works with that. If yours doesn't, Cloudive says so and goes on with the one the phone chooses.
- **Photo** and **Camera** add a picture to your next message. From other apps, share a picture or some text to **Ask Cloudive**.
- **Explain**, **Summarize** and **Translate** are about whatever is on the screen. **Show me** has it point at where to tap, instead of doing it for you.

**Your chats** are in the app, which Cloudive's icon opens once it's set up. Pull an answer up, or tap the arrows in its corner, to open it there and go on with it. Chats are saved on the phone and nowhere else, and each message is deleted after 30 days, or the next time Cloudive runs after that, except in chats you pin. Search them from the list. Tap **⋮** beside one, or its title when it's open, to pin, rename, share, copy or delete it. You can delete them sooner, or in the **Chats** tab of Cloudive's settings, keep them for longer or shorter or turn saving off. When you go on with an old chat, the AI gets what was said in it again. Opening the panel after 30 minutes without a word starts a new chat. There you can also change how long that is, or have it start a new one every time.

**Listen**, below an answer, reads it out loud. You can also have that happen by itself, for every answer or only when you asked by talking. To let you circle something right away, Cloudive takes a picture of the screen when the panel opens. It stays in the phone's memory, isn't sent unless you circle something, and is gone when the panel closes. What you circle goes to the AI you chose along with the rest of the screen, and what you open in Google Lens goes to Google.

**Unrestricted mode** has Cloudive do what you ask without checking with you first, also when that sends, buys or deletes something. It's off unless you turn it on, with the shield in the panel, in Live or in the app, or in the **Tasks** tab of the settings, and that takes your fingerprint, or your phone's PIN, pattern or password. Android does that check, and Cloudive only hears whether it was right. While it's on, the shield is red and crossed out, also in the strip, and the panel has a red edge. Tap it again to turn it off. It turns itself off when your phone locks or its screen goes off, and after an hour. It can't be turned on during a task, and doesn't change what works on the lock screen. You can still stop it or take over at any time. The AI can get things wrong, or be misled by what it reads, and nothing stops it to ask while this is on.

**Make it yours** in the **Look** tab of the settings: light, dark or black, in one of seven colors or your wallpaper's, with rounder or squarer corners, larger or smaller text, and a larger or smaller ball of light. The ball can also have rings go out from it while you talk, swell or stay still, and react more or less strongly, faster or slower. It shows what you'd get before you save.

**Hold Cloudive's icon** for shortcuts to **Ask**, **Live** and **New chat**.

If you use the Material Island app, version 1.4 or later, Cloudive's status shows in the island around the camera instead of in the strip. Expand it for the stop button and to send a message. Its quick panel also has buttons to ask Cloudive something and to talk to it. There's nothing to set up beyond turning both on in Accessibility settings. The strip comes back where the island doesn't go, such as in landscape.

## Use it

- **Type or talk.** Once the microphone is on, it keeps listening until you turn it off or hide the bar. The first use downloads a speech model: 574 MB if your PC has a good graphics card, or a less accurate 190 MB one if not. You can switch in Settings, and choose which microphone it listens with there too.
- **It stays small.** Listening, it's a circle at the top of the screen, with a ring that moves with your voice. It widens to show what it's doing. For typing, it's a short bar. Point at the circle for more buttons.
- **Read what it says** in captions at the bottom of the screen while it works. Clicks go straight through them. Your own spoken words show there too, so you can see what it heard.
- **Get the whole answer** in a window of its own when it finishes. It stays until you close it or start something else, and doesn't take the keyboard from what you're doing. You can copy it, open its links, or choose **Reply** to go on. **Listen** reads it out loud with your PC's own voice, and in the **Voice** tab of Settings you can have that happen by itself. Say "stop" to quiet it.
- **Look back** with **History** in the **…** menu: read, search, ask again, or go on with an earlier task. Cloudive knows what you said before until you choose **New task** there. In the **General** tab of Settings, you can have it start one every time you open the bar.
- **Save what you ask for often** as a task, and run it from **Saved tasks** in the **…** menu.
- **Send a picture** by pasting or dropping it into the typing bar. Press Up there for your earlier messages.
- **Move it** by dragging, or pick a position and size in Settings. The captions change size with it.
- **Open apps, play music and more.** For opening apps and web pages, the volume, music, and the date, time and battery, it asks the PC directly instead of using the mouse.
- **Change course** at any time by sending another message.
- **See what it's doing.** The icon is wind while the AI thinks, a racing cloud while it acts, and the sun when it's your turn. While the AI has the mouse, the edge of the screen glows, and on Windows the pointer turns blue. It's a daytime sky or a night one, to match your PC, or whichever you pick in Settings.
- **Take over** by using your mouse or keyboard. The AI pauses until you hand back control.
- **Stop** with the stop button, by pressing Esc twice, or by saying "stop".
- **Show me** (in the **…** menu) highlights where to click and leaves the clicking to you.
- **Have it ready** whenever you sign in by turning that on in the **General** tab of Settings. On Ubuntu, that can take [a line in Hyprland's settings](#on-ubuntu) instead.

## What to know before you trust it

- During a task, screenshots of the monitor you're using go to the AI you chose. Close anything private first. Speech is turned into text on your PC, and API keys are encrypted. On Windows, that's for your Windows account. On Ubuntu, it's [less protection](#on-ubuntu).
- The AI is told to ask before sending, deleting, buying and similar. As a backstop, Cloudive also checks the button about to be clicked and asks if its name matches a list you can edit in Settings. It also asks before opening a terminal and before running each command in one, but it can't spot a terminal that's built into another app, such as a code editor. Some apps don't say what their buttons are called, so this can miss things. On Ubuntu, that can include apps that were already open when Cloudive started.
- Web pages and emails can contain text written to trick an AI. It's told to ignore such instructions, but no AI does so every time. Watch what it does, and don't use it for banking.
- What you ask and the answers are saved on your PC, unencrypted, for 30 days. In the **General** tab of Settings, you can keep them for longer or shorter, or not at all. Going on with an earlier task sends what was said in it to the AI again.
- Once a day at most, Cloudive asks GitHub whether there's a newer version, and tells you if there is. It sends nothing about you, and never downloads or installs anything by itself. You can turn this off in Settings.
- On Windows, if Cloudive is ended from Task Manager partway through a task, the pointer can stay blue. Open Cloudive again to put it back.
- It can't control its own windows. On Windows, it can't control apps running as administrator or Windows' own permission prompts either. If a prompt comes up partway through a task, answer it within a minute and Cloudive carries on.

- On a phone, some apps, such as banking ones, block screenshots, so it can't see them. It won't type into password fields or change its own settings.

## How it works

It takes a screenshot, asks the model for the next few actions, carries them out, and repeats.

"Claude (via Claude Code)" runs the unmodified copy of Claude Code you installed yourself, with its file and command tools turned off, and only its web search and Cloudive's own mouse and keyboard tools turned on. Searches go to Anthropic. With the other AIs, looking something up still takes a browser on your screen. You sign in inside Claude Code, and Cloudive never sees your login. How you may use a Claude plan is between you and Anthropic: see [their terms](https://code.claude.com/docs/en/legal-and-compliance).

| Folder | What's there |
| --- | --- |
| `src/Cloudive/Agent` | The loop, the instructions given to the model, and the safety checks |
| `src/Cloudive/Providers` | One adapter each for Claude, OpenAI and OpenAI-compatible APIs |
| `src/Cloudive/Native` | Screen capture, mouse and keyboard |
| `src/Cloudive/Voice` | Speech recognition, and reading answers out loud |
| `src/Cloudive/UI` | The bar, the captions, the answer, the history, the pointer and Settings |
| `src/Cloudive/Link` | Letting your phone use this PC's Claude Code |
| `src/Cloudive.Linux` | The app for Ubuntu. It shares whatever isn't about Windows itself with the Windows one, and has its own screen capture, mouse, keyboard, microphone, voice and UI |
| `src/Cloudive.Android` | The Android app. It shares `Agent` and `Providers` with the Windows one, and has its own screen, touch, voice and UI |

## Build it

With the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) installed:

```powershell
dotnet publish src/Cloudive -c Release -o publish
.\publish\Cloudive.exe
```

For the Ubuntu package, on Ubuntu 26.04 or later:

```bash
sudo apt install dotnet-sdk-10.0 patchelf
bash installer/linux/build.sh
sudo apt install ./dist/Cloudive-Linux-amd64.deb
```

`bash installer/linux/build.sh arm64` builds one for ARM PCs. Nobody has tried that one yet, and releases don't have it.

For the Android app, with the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), JDK 21 and the Android SDK (platform 36) installed:

```powershell
dotnet workload install android
dotnet publish src/Cloudive.Android -c Release
```

The one to install ends in `-Signed.apk`. It's signed with a key made for your PC, and a phone only accepts updates signed with the same one, so to go between your own build and a released one, uninstall it first.

To release a new version, change `Version` in `src/Cloudive/Cloudive.csproj`, describe it in `installer/notes/v<version>.md`, commit, and push a tag such as `v0.2.0`. GitHub tests it, builds the installer and the Ubuntu package, and publishes the release with both. The Ubuntu package takes its version from the same place.

The APK is signed on the maintainer's PC, because the key isn't on GitHub. Set `ApplicationDisplayVersion` to the same version and raise `ApplicationVersion` by one in `src/Cloudive.Android/Cloudive.Android.csproj`, publish it with that key, and add it to the release with `gh release upload` as `Cloudive-Android.apk`. The app only mentions a new version once that file is there.

## Test it

```powershell
dotnet test tests/Cloudive.Tests
```

For the Ubuntu app, on Ubuntu. Its tests also run on Windows, except for the ones that need Linux:

```bash
DOTNET_ROLL_FORWARD=Major dotnet test tests/Cloudive.Linux.Tests
```

The first part of that is only needed without .NET 8, which Ubuntu 26.04 doesn't have.

These tests for Windows do nothing unless you ask for them:

- `CLOUDIVE_PLAN=1` has Claude fill in a drawn form, using a little of your plan's limits. It doesn't touch your screen.
- `CLOUDIVE_RENDER=<folder>` saves pictures of each window. Nothing appears on screen.
- `CLOUDIVE_SPEECH=Standard` or `Best` has a Windows voice read commands to the speech recognition, without playing or recording anything. It downloads the speech model if you don't have it.
- `CLOUDIVE_LIVE=<folder>` runs the real app against a small test window with a scripted model, then presses its shortcuts. **It takes over the mouse and keyboard and turns on the microphone for several seconds, and saves screenshots of your desktop to that folder.** Don't touch anything until it finishes.

## Credits

Cloudive is an independent project. It isn't made or endorsed by Anthropic, OpenAI or Google. The open-source software it includes is listed in [installer/licenses](installer/licenses/THIRD-PARTY-NOTICES.txt).

## License

[MIT](LICENSE). The parts it is built with keep their own licenses, listed in [installer/licenses](installer/licenses/THIRD-PARTY-NOTICES.txt).
