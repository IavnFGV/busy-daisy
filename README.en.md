<p align="center"><img src="docs/images/flower.png" alt="" height="200"></p>
<h1 align="center">Busy Daisy</h1>
<p align="center"><a href="README.md">Русский</a> · <b>English</b></p>

Busy Daisy (Ромашка in Russian) turns calls, audio and video into text and shows who speaks. Speech is recognized on your computer, the sound never leaves it. The text goes to the service you choose only if you allowed it to write minutes for that recording. With Ollama the text stays on the computer.

**Tell the people you talk to that you are recording.** In many countries the law requires it.

| A call and its minutes | Dark theme |
| --- | --- |
| ![A call](docs/images/call-light.png) | ![Dark theme](docs/images/call-dark.png) |

*All pictures show invented recordings. The windows are in Russian here; the program speaks English too.*

## What it does
- Listens to the microphone and the sound of the computer, so it works with any program for calls.
- Warns before a call if one of the two tracks is not chosen. You can record only the microphone or only the computer. If a device goes away, the other track goes on, and the recording resumes when the device returns.
- Shows a draft while a phrase is being said and the final text when it is over. Understands English, Russian and 23 more European languages.
- Tells speakers apart. You can name them, correct one line or join two speakers into one.
- Writes minutes during a call: questions, decisions and tasks. Choose Gemini (with a paid key), Claude, ChatGPT, your own server, Codex with a ChatGPT subscription, or Ollama on your computer. Codex and Ollama write the minutes once, after the call; Ollama gives only topics and main points.
- Shows a muted microphone with a bright red line and warns if the microphone icon does not match the sound.
- Hides and brings back all its windows with Ctrl+Shift+F9.
- Lives near the clock. The menu there starts and stops a recording and opens recordings and settings. Closing a window does not end the program, “Exit” in the menu does.
- Speaks Russian and English. The language comes from Windows; change it in Settings → “Look”, open windows change at once.
- Can start with Windows, if you turn it on: it goes to the clock, opens no windows and records nothing by itself.

## Recordings and projects
- Calls, audio and video are listed by day. A recording can be renamed, corrected, copied or moved to the Recycle Bin; the last deletion can be undone.
- Transcribes MP4, MKV, MP3, M4A and other files. Drop several files or a whole folder: they go one after another, and the text can be read while it is being made.
- Ctrl+F searches a conversation. The player below shows loudness and the colors of the speakers, plays up to 2× and follows the text. Video opens in its own window.
- A recording of an hour and longer has a strip of the whole recording above the player: drag along it, and the scale shows that part closer.
- A second model checks every phrase in Russian, English and Ukrainian. Where the models heard different words, the word is underlined and a daisy grows beside the name: click it and choose the right one, even during a call.
- Double-click a phrase to correct its words. What the model heard is kept beside it and can be brought back.
- The text can be saved as plain text, Markdown, or SRT and VTT subtitles.
- “Who speaks” sorts the voices again, “Text” shows the places that were not recognized and tries them once more.
- Several recordings can form a project, for example a lecture in parts.
- Minutes can be written for several recordings at once. A cloud model gets the text only after you agree for these recordings.
- If the computer cannot keep up with a long call, the missed place is marked “not recognized”, and the sound is saved in full.
- Sound and text are kept on your disk. Old sound can be deleted by age.

![The list of recordings](docs/images/list-light.png)

## Why Busy Daisy
The English word *daisy* grew out of the Old English for “day’s eye”: the flower opens at dawn and closes for the night. And in 1961 at Bell Labs an IBM computer, one of the first to sing, sang the song Daisy Bell. The program opens up to a conversation and turns voice into text. Its hero is the little tail of the daisy: in every icon it becomes the main part.

Busy Daisy grows in the [Busy Garden](https://github.com/IavnFGV/busy-garden), a family of small programs that look and move alike.

Until version 0.20 the program was called “Стенограф” (Handy Steno). Recordings, settings and updates are the same.

## What you need
Windows 10 or 11 (64-bit), 16 GB of memory and 7 GB of disk while it prepares, about 2 GB after that. It works best on Intel Core Ultra: the NPU recognizes speech, and without an NPU the processor does. A suitable built-in Intel graphics card helps to tell the voices in files apart, without it the processor does the work.

## Install
1. Download the installer `…-setup.exe` from the [releases page](https://github.com/IavnFGV/busy-daisy/releases) and run it. Administrator rights are not needed. The file is not signed, so Windows may warn you: “More info”, then “Run anyway”.
2. Start the program and press “Download”. It loads the models once, 3.0 GB. You can pause or close the window, and the download goes on from the same place. After that recognition needs no internet.
3. To tell speakers apart, open Settings → “Speakers”. The model is free, but its authors ask you to sign in to Hugging Face and accept the terms.
4. If people in your calls speak another language than Russian, English or Ukrainian, for example German or Polish, choose “Other languages” in Settings → “Recording”.

## Update
The program asks GitHub once a day whether there is a new version, and you can turn that off in Settings → “Update”. It downloads and installs only when you press the button. A call, a transcription or minutes in progress are finished first. While the new version is being installed, a daisy grows on the screen and shows the percents. If the installation fails, the previous version opens and offers to send a report. Recordings stay.

If Busy Daisy fails, a window opens where you can update it and write to the developer. If it does not answer, start it again, and you see the same window. What was recorded before the failure is saved.

## What goes to the network
- GitHub: once a day a question about a new version; the installer when you press the button. Nothing about you or your recordings is sent.
- Hugging Face, PyPI and PyTorch: the models and the tool that prepares them, when you press “Download”, turn on speakers or choose the other speech model.
- The service you chose for minutes: the text of a recording, only if you allowed it for that recording.
- The developer: your message, when you press “Send”. With the text and the screenshots go the versions of the program and Windows, a random number of this installation and the work log: which actions worked and which did not. The log has no recordings and no text of calls. You can look at all of it before sending.

Sound is never sent.

## Where the recordings are
Usually in `%LOCALAPPDATA%\HandySteno\recordings`. You can choose another folder in the settings. OneDrive does not suit: it would send the calls to the cloud, and the program warns about it.

## Moving from Video Descriptor
Settings → “Recording” → “Move the recordings”. The videos are neither copied nor deleted. Do not remove Video Descriptor until the summary says that everything has been moved and you have opened a couple of old recordings. The steps are in the [Russian README](README.md).

## Run from source
You need [.NET SDK 10](https://dotnet.microsoft.com/download/dotnet/10.0). `setup.cmd` brings its own Python.

```
git clone --recurse-submodules https://github.com/IavnFGV/busy-daisy
cd busy-daisy
setup.cmd
handy-steno.cmd
```

`handy-steno.cmd --demo` shows an invented call without a microphone and models.

## How it was measured
Intel Core Ultra with an NPU, 32 GB of memory, two tracks of 10 minutes at once: the final text is ready 1.25 s after the end of a phrase in half of the cases and 1.46 s in 90 %, no sound was lost, memory 3.0 GB. Files go 7.8 to 14.7 times faster than they play. Details are in the [Russian README](README.md).

## What is not good yet
- The program mixes speakers up, especially when there are many or their voices are alike. It marks its doubts with “?”.
- When people speak at once, the words go to one of them or to nobody.
- The microphone button was checked on Plantronics Blackwire 3220 only.
- Minutes were checked on invented conversations only. There may be extra items.
- Speech is not translated.

## For developers
The documents are in Russian: [architecture](docs/architecture.md), [decisions](docs/decisions.md), [rules and commands](AGENTS.md).

Report a problem right from the program: Settings → “Write to the developer”. You see everything that will be sent.

Licence [AGPL-3.0](LICENSE). Models and libraries belong to their authors, see [THIRD-PARTY.md](THIRD-PARTY.md).
