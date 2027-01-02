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
- Warns before a call if one of the two tracks is not chosen. You can record only the microphone or only the computer. If a device goes away, the other track goes on, and the recording resumes when the device returns. If the call cannot be saved, free some space or give access to the folder and press “Try again”.
- Shows a draft while a phrase is being said and the final text when it is over. Understands English, Russian and 23 more European languages.
- Tells speakers apart. You can name them, correct one line or join two speakers into one.
- Writes minutes during a call: questions, decisions and tasks. Choose Gemini (with a paid key), Claude, ChatGPT, your own server, Codex with a ChatGPT subscription, or Ollama on your computer. Codex and Ollama write the minutes once, after the call; Ollama gives only topics and main points. During a call the minutes are in a window beside it, which moves together with the call. The items can be edited and copied.
- Shows a muted microphone with a bright red line and warns if the microphone icon does not match the sound. The button of a headset can be checked in Settings → “Recording”.
- Hides and brings back all its windows, the video too, with Ctrl+Shift+F9. It remembers their places and sizes.
- Lives near the clock. The menu there starts and stops a recording and opens recordings and settings. A double click opens the recordings, and during a call the window of the call. Closing a window does not end the program, “Exit” in the menu does. If something is still being saved or transcribed, the program asks whether to finish it first. Started again, it brings up the windows that are open.
- Speaks Russian and English. The language comes from Windows; change it in Settings → “Look”, open windows change at once.
- Looks as Windows does, light or dark, or as you choose in “Look”; the colors change the icon too. The animation can be turned off. “Reset settings” returns all the settings and does not touch the recordings, their folder, the keys and the models.
- Can start with Windows, if you turn it on: it goes to the clock, opens no windows and records nothing by itself.

## Recordings and projects
- Calls, audio and video are listed by day. A recording can be renamed, corrected, copied or moved to the Recycle Bin, one or several at once; the last deletion can be undone. A right click or “⋯” opens the menu of a recording.
- Transcribes MP4, MKV, MP3, M4A and other files. Drop several files or a whole folder: they go one after another, and the text can be read while it is being made. During a call the queue waits. If there is no speech in a file, the program says why.
- Ctrl+F searches a conversation. The player below shows loudness and the colors of the speakers, plays up to 2× and follows the text. A frame of the video is shown above the scale under the pointer, and the video opens in its own window. A recording can have its own window too, and so can its minutes.
- Above the loudness there is a garden bed: a tractor driver ploughs it while the loudness is measured, and a gardener plants daisies of the color of the speaker where another person begins to talk. Under the pointer a magnifier shows the place larger.
- A recording of an hour and longer has a strip of the whole recording above the player: drag along it, and the scale shows that part closer.
- A second model checks every phrase in Russian, English and Ukrainian. Where the models heard different words, the word is underlined and a daisy grows beside the name: click it and choose the right one, even during a call. If the second model was late or failed, the phrase says “not checked”, and the words of the first model stay.
- Double-click a phrase to correct its words. What the model heard is kept beside it and can be brought back.
- You can save the transcript as plain text, Markdown, or SRT and VTT subtitles. In Markdown and subtitles, partially recognized speech keeps the “[part not recognized]” note even after you edit the words. In subtitles, the note appears below the last words of the passage without changing their timing.
- “Who speaks” shows how much each person said. You can listen to each one, give a name, join two into one or sort the voices again. “Text” shows the places that were not recognized and tries them once more, or the whole recording; names and your corrections stay, and the previous text can be brought back. It works for recorded calls too, while their sound is on the disk; if the sound is missing, incomplete or only in the cloud, the window says so.
- Several recordings can form a project, for example a lecture in parts. They are read and played one after another, each has its own minutes.
- Minutes can be written for several recordings at once. A cloud model gets the text only after you agree for these recordings.
- If the computer cannot keep up with a long call, the missed place is marked “not recognized”, and the sound is saved in full.
- If the speech detector fails during a call, the sound is still recorded, and the place without text is marked to its end: “not recognized until 12:40”. What was already heard stays.
- If the speech model or the speech detector stops answering during a call, the window says so after half a minute. While the model may still come back, the window says it is waiting. If it does not, there will be no more text in this call. The sound is still recorded, and what was missed is marked “not recognized”.
- Sound and text are kept on your disk. Old sound can be deleted by age; if not everything in a recording was transcribed, the program asks first.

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
3. To tell speakers apart, open Settings → “Speakers”. The model is free, but its authors ask you to sign in to Hugging Face and accept the terms. Without it everyone except you is called “Others”.
4. If people in your calls speak another language than Russian, English or Ukrainian, for example German or Polish, choose “Other languages” in Settings → “Recording”.

## Update
The program asks GitHub whether there is a new version once a day and when you open Settings → “Update”. The installed version and the new one stand there side by side. The daily check can be turned off. It downloads and installs only when you press the button, and a broken download can be continued. If a call, a transcription or minutes are in progress, the program asks to restart after they are finished. Versions before 0.8.0 are updated once with the installer from the releases page. While the new version is being installed, a daisy grows on the screen and shows the percents. If the installation fails, the previous version opens and offers to send a report. Recordings stay. When you remove the program, it asks only about the models.

If Busy Daisy fails, a window opens where you can update it and write to the developer. If it does not answer, start it again, and you see the same window. What was recorded before the failure is saved. Other folders that lie beside the recordings are not touched. If a part of a file is damaged, the rest still opens, the gap is marked, and the damaged file is kept.

## What goes to the network
- GitHub: a question about a new version once a day and when you open “Update”; the installer when you press the button. Nothing about you or your recordings is sent.
- Hugging Face, PyPI and PyTorch: the models and the tool that prepares them, when you press “Download”, turn on speakers or choose the other speech model.
- The service you chose for minutes: the text of a recording, only if you allowed it for that recording.
- The developer: your message, when you press “Send”. With the text and the screenshots go the versions of the program and Windows, a random number of this installation and the work log: when the program was started, what is chosen in it, what computer it is, what worked and what did not, and how fast the services answered. The log has no recordings, no text of calls, no names and no folders. You can look at all of it before sending.

Sound is never sent.

## Where the recordings are
Usually in `%LOCALAPPDATA%\HandySteno\recordings`. You can choose another folder in the settings. The choice is common for all copies of the program on this computer, and neither an update nor removing the program resets it. OneDrive does not suit: it would send the calls to the cloud, and the program warns about it.

## Moving from Video Descriptor
The videos are neither copied nor deleted: both programs only point to them.

1. Move the recordings. Busy Daisy offers it in the list of recordings, and you can repeat it in the settings: “Video Descriptor recordings” → “Move the recordings”. The text with your corrections, the names, the projects, the summary and the article are moved. The summary and the article are not shown in the window yet. What has been moved is not moved twice. You see how many recordings have been looked through, and calls work as usual meanwhile. If you close the program halfway, what has been moved stays, and the next start offers to finish.
2. Read the result: which folder the recordings came from, how many were moved, what failed and why. If recordings are only in the cloud, download them and repeat. Do not remove Video Descriptor until everything has been moved.
3. Open a couple of old recordings in Busy Daisy: the text, the speakers, the sound.
4. Copy the folder with the recordings of Video Descriptor, it is named in the result, to a place outside its installation. Usually it is inside the program, in `windows-app\runtime\workspace` of its folder (`%LOCALAPPDATA%\Programs\VideoDescriptor`), and may be lost when you remove it.
5. Remove Video Descriptor: Windows Settings → “Apps” → “Installed apps”.
6. Open a couple of the moved recordings again and make sure that everything is in place.

## Run from source
You need [.NET SDK 10](https://dotnet.microsoft.com/download/dotnet/10.0). `setup.cmd` brings its own Python. The models are shared with the installed program.

```
git clone --recurse-submodules https://github.com/IavnFGV/busy-daisy
cd busy-daisy
setup.cmd
handy-steno.cmd
```

`handy-steno.cmd --demo` shows an invented call without a microphone and models. `handy-steno.cmd --demo --demo-errors` shows a device that goes away and returns, a speech model that stops answering, and an error of saving.

## How it was measured
Intel Core Ultra with an NPU, 32 GB of memory, two tracks of 10 minutes at once: the final text is ready 1.25 s after the end of a phrase in half of the cases and 1.46 s in 90 %, no sound was lost, memory 3.0 GB. Measured on ready recordings with a version before 0.10.0, without recognition at the beginning of a pause. The worst phrase took 2.19 s, the memory reached 3.1 GB.

Files, version 0.10.0, Intel Core Ultra 7 258V, 32 GB of memory: six pieces of lectures, 3 minutes each, go 14.7 times faster than they play, with the loading of the models; 29 different files, 4 hours of sound, on a computer busy with other programs, 7.8 times.

## What is not good yet
- The program mixes speakers up, especially when there are many or their voices are alike. It marks its doubts with “?”.
- When people speak at once, the words go to one of them or to nobody.
- The microphone button was checked on Plantronics Blackwire 3220 only. The program does not switch the microphone without your click.
- If Windows cannot play a file, only its text can be used. Files that are only in the cloud must be downloaded first.
- Minutes were checked on invented conversations only. There may be extra items, and Ollama gives only topics and main points.
- A model may send minutes with a damaged character, such as half of an emoji. “�” stands in its place, the rest of the text is whole. If the answer cannot be read at all, the minutes stay as they were and the program asks again. Recording and transcription go on meanwhile.
- Speech is not translated: the local models we tried could not do it.

## For developers
The documents are in Russian: [architecture](docs/architecture.md), [decisions](docs/decisions.md), [rules and commands](AGENTS.md).

Report a problem right from the program: Settings → “Write to the developer”. You can add up to five screenshots; the program takes none by itself. You see everything that will be sent.

Licence [AGPL-3.0](LICENSE). Models and libraries belong to their authors, see [THIRD-PARTY.md](THIRD-PARTY.md).
