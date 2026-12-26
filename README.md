<div align="center">

<img src="docs/pictures/icon.png" width="96" alt="">

# LiveSubs

<a href="https://github.com/projecthuman1"><img src="docs/pictures/made-by.png" height="31" alt="Made by projecthuman1"></a>
&nbsp;&nbsp;
<a href="https://ko-fi.com/projectandbunny" title="Support projecthuman1 on Ko-fi"><img src="docs/pictures/support.png" height="31" alt="❤️ Support"></a>

**Live translated subtitles for anything that plays on your Windows PC**

[![Newest version](https://img.shields.io/github/v/release/projecthuman1/LiveSubs?label=version&color=6246E2)](https://github.com/projecthuman1/LiveSubs/releases/latest)
![Windows 11](https://img.shields.io/badge/Windows-11-4285FF)
[![MIT licence](https://img.shields.io/badge/licence-MIT-4285FF)](LICENSE)

<a href="https://github.com/projecthuman1/LiveSubs/releases/latest"><img src="docs/pictures/download.png" width="280" alt="Download for Windows"></a>

Free · No account · Everything is worked out on your own PC

<img src="docs/pictures/live.png" width="860" alt="Two friends fish at a lake in a film. What they say in German appears as subtitles, with the English translation under it, while they speak.">

</div>

A German video without subtitles? A stream, a film, a podcast, a call? LiveSubs listens to the sound of your PC, writes down
what is said, translates it and shows it on top of everything, like the subtitles you know from YouTube or films.

## What it can do

<table>
<tr>
<td width="50%" valign="top">
<img src="docs/pictures/move.png" alt="The subtitles while they are moved, with buttons to lock them, show the original, change the size and hide them">
<h3>Put them where you want</h3>
Drag the subtitles anywhere and make them bigger or smaller. Then <b>lock</b> them: they stay there, and your clicks go through to the video or game behind them.
</td>
<td width="50%" valign="top">
<img src="docs/pictures/film-look.png" alt="Subtitles without a box, only the translation, like in a film">
<h3>Like YouTube or like a film</h3>
With a dark box or without one. Show only the translation, or <b>the original language too</b>, with the translation under it.
</td>
</tr>
</table>

### See who is speaking

Everybody who speaks gets <b>a colour of their own</b>, like in the picture at the top. LiveSubs tells people apart by their voice.
It does not know who they are, needs hardly anything of your PC for it, and you can switch it off.

### Calm to read

Words you have read <b>stay where they are</b>. New ones fade in, a corrected word fades out before the right one comes, and a finished
sentence glides up once when the next one begins.

### Read it again later

What was said is saved in the history, with a mark in the colour of who said it. You can search it and save it as text, as a subtitle file (.srt) or as a table (.csv).

<p align="center">
<picture>
<source media="(prefers-color-scheme: dark)" srcset="docs/pictures/window-dark.png">
<img src="docs/pictures/window-light.png" width="860" alt="The LiveSubs window: the languages, Start and Stop, earlier sessions on the left and everything that was said on the right">
</picture>
</p>

### Make them yours

Look, size, width, font, colours and shortcuts: you see every change right away. And you choose what LiveSubs listens to:
everything, only one program, or only one speaker or headset.

<p align="center">
<picture>
<source media="(prefers-color-scheme: dark)" srcset="docs/pictures/settings-dark.png">
<img src="docs/pictures/settings-light.png" width="860" alt="The settings for the look, size, width, box, font and colours of the subtitles">
</picture>
</p>

## What you need

- Windows 11, 64-bit.
- An internet connection the first time, to download the files for speech and translation. That can be about 2 GB, so have
  some more space than that free. After that it works offline.
- A reasonably modern processor.
- For the best translation, a graphics card (or built-in graphics) with about 2.5 GB of free memory. Without it, LiveSubs uses a
  smaller translator on the processor. Then you have to choose the spoken language yourself (**Automatic** does not work), and
  only languages that Firefox can translate are available.

## Install

1. Download `LiveSubs-Setup-….exe` from the [Releases page](https://github.com/projecthuman1/LiveSubs/releases).
2. Start it. You do not need to be an administrator.
3. **Windows may warn you** with "Windows protected your PC". That is because the installer is not signed; a certificate costs
   money every year. If you downloaded it from the page above, click **More info** and then **Run anyway**.
4. LiveSubs asks which language you hear and which one you want to read, and downloads what it needs.

### Updates

Once a day LiveSubs looks for a new version. If there is one, the main window says so; press **Update**, and LiveSubs downloads it,
closes, installs it and comes back by itself. Your settings and history stay. *Settings > Updates* looks right away, and there you
can also turn the daily look off.

To remove it, use *Settings > Apps > Installed apps* in Windows. You are asked whether the downloaded files and your saved
subtitles should go too.

## Use it

1. Pick the languages under **From** and **To**.
2. Press **Start** and play something.
3. Drag the subtitles where you want them, then press **Lock subtitles**.

These keys work everywhere. You can change them in the settings.

| Keys | What they do |
|---|---|
| Ctrl + Shift + F9 | Lock or unlock the subtitles |
| Ctrl + Shift + F10 | Show or hide the subtitles |
| Ctrl + Shift + F11 | Start or stop |

## Your privacy

- The sound is worked on in memory, on your PC. It is never saved and never sent anywhere. What makes a voice recognisable is
  forgotten when you press Stop; the history only has a number, like "Speaker 2".
- The history is a file on your PC, in `%LOCALAPPDATA%\LiveSubs`. You can delete one session or everything, or turn it off.
- LiveSubs goes online only to download the speech and translation files, from Hugging Face and Mozilla, and to look for a new
  version on GitHub once a day, which you can turn off. No accounts, no statistics.

## Good to know

- The subtitles come a moment after the words, because LiveSubs has to hear them first. While somebody is still speaking,
  a word can change. This is normal, above all with German, where the verb often comes last. The old word fades out and the
  right one fades in at the same place; the words before it stay where they are, those after it move over if they have to.
- New words always begin in the same line. When a sentence is finished and the next one starts, it glides up once and stays there a
  moment longer, so you can finish reading it. If you like it better without movement, turn off *Smooth changes* in the settings.
- Every sentence is translated on its own. A word like "it" or "she" can come out wrong when it points to the sentence before.
- The colours are right most of the time, not always. A new person can have somebody else's colour for a moment, very short words
  are guessed, and when two people share a sentence it has one colour. There are up to eight colours; after that they are used again.
  Each time you press Start, LiveSubs begins to tell people apart anew, so somebody can get another colour than before.
- It makes mistakes, mostly with loud music, several people at once, strong dialect and names. Please do not rely on it when
  it really matters.
- Songs can turn into subtitles too.
- **Games in "exclusive fullscreen" cover the subtitles.** Set the game to "borderless" or "windowed".
- Some protected streams may not let other programs hear their sound. LiveSubs then hears silence.
- The times in a saved .srt file count from the moment you pressed Start, not from the start of the video.

## Build it yourself

<details>
<summary>For developers</summary>

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and, for the installer, [Inno Setup 6](https://jrsoftware.org/isdl.php)
and the newest [Microsoft C++ runtime](https://aka.ms/vc14/vc_redist.x64.exe).

```powershell
Set-ExecutionPolicy -Scope Process Bypass    # Windows runs no scripts otherwise; only for this window
.\tools\fetch-native.ps1                    # llama.cpp and the speech detector, into third_party\
dotnet build LiveSubs.sln
dotnet test LiveSubs.sln
.\installer\build.ps1                       # installer into dist\
```

Tests that need the downloaded speech and translation files, German test recordings or a graphics card are skipped when these are
not there. The environment variable `LIVESUBS_MODELS` names the folder with the downloaded files (else a folder `LiveSubs-models`
next to the repository is used), and `LIVESUBS_CLIPS` the one with the recordings (else `LiveSubs-clips`; German [FLEURS](https://huggingface.co/datasets/google/fleurs)
clips in `dev\`, their text in `de_dev.tsv`). `LIVESUBS_DATA` moves settings and history to another folder, so that trying things
out does not touch your own. The pictures on this page are made by the
tests too, when `LIVESUBS_PAGE_PICTURES` names a folder for them.

How it works inside is described in [docs/DESIGN.md](docs/DESIGN.md).

</details>

## Thanks

The idea comes from [VRCT](https://github.com/misyaguziya/VRCT), a translator for VRChat. LiveSubs is written from scratch, and it
stands on a lot of other free work: Parakeet by NVIDIA and Moondream, sherpa-onnx, WeSpeaker, Whisper, Hy-MT3 by Tencent, llama.cpp,
Firefox Translations by Mozilla and more. All of them, with their licences, are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

LiveSubs itself is under the [MIT License](LICENSE).
