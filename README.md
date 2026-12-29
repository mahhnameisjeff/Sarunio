# Sarunio

A native Windows app for talking out loud with AI characters that run entirely on your own PC.
The name comes from the Latvian word *saruna*, conversation.

You speak, the character answers with its own voice, and you can interrupt it at any time. There is no account, no cloud
service and no telemetry. The internet is used only for downloads that you start yourself.

**[Download Sarunio for Windows](https://github.com/mahhnameisjeff/Sarunio/releases/latest)**, and see [how to install it](#install).

**Status:** version 0.8.0, an early version. So far it has been tried on one PC with an AMD Radeon graphics card with 12 GB.

![A conversation with Emma, one of the example characters: she is told to be mysterious, a music box starts to play by itself, she reacts, and the app draws the moment](docs/chat.png)

## What it can do

In short:

- Talk by voice or by typing, hands-free if you like, in many languages, and interrupt at any time
- Characters with a face, a voice and a memory of their own: write them, have them written, or import them
- Voices with moods, and voices made from a description
- Pictures of your characters and of what is happening, with the same face every time
- Steer the story while you talk: say what happens, or tell a character how to play
- Scenes with two to four characters
- Games can let you talk with your characters too: walk around in a [garden with two gnomes](https://github.com/mahhnameisjeff/GnomeGarden)
- Setup picks the models that suit your PC. Those who know models choose from more than 40, or use their own files
- Everything stays on your PC, sealed if you like

The rest of this list says more about each.

**Talking**

- **Speak or type:** hold a button or the Space bar, or go hands-free. Without a microphone you can type.
- **Your language:** choose one language, and characters listen, answer and speak in it. 26 languages have voices that run
  on any PC, among them English, Latvian, German, French, Spanish and Japanese; not all of them were tried yet, and the app
  says which. The voices with moods speak 30 languages. How well a character talks depends on the chat model: the small ones
  are best in English.
- **Loads when you begin:** the app opens with your last conversation on the screen. The models are loaded only when you press
  the talk button or write something, so a look around costs no graphics memory.
- **Natural turns:** a pause to think does not count as the end of your sentence ([Smart Turn](https://github.com/pipecat-ai/smart-turn)),
  and you can interrupt the character at any time.
- **Microphone test:** says whether your microphone is good enough, what was understood, and what helps when it is not.
  While you talk, words made up from noise are left out instead of being answered.
- **Answers of the length you like:** short, medium or long. An answer that runs on much longer is ended after a sentence.
- **No going round in circles:** some models begin to repeat themselves. The app watches for that over the whole conversation,
  and keeps sentences that were already said several times away from the model.
- **Easy to read:** choose the text size and line spacing, a compact view, and whether each message shows when it was
  said.
- **Change what you said:** edit any of your recent messages and send it again; the character answers from there.
- **Tell what happens:** you spill your drink, a dog barks outside, the lights go out. Press the button beside the box for
  typing, or begin with "Narration: …", by voice or in writing. The character reacts with words, an action or both.
- **Just listen:** press "Go on", and the character continues without you. If you like, it does so by itself when you say
  nothing for a while.
- **Direct a character while you talk:** press the megaphone beside the box for typing, or begin with "Direction: …", and say
  how to play: "be more suspicious". It is not said in the story and holds in this conversation, or for good if you keep it.

**Voices**

- **Voices with moods (optional):** each answer is spoken in its own mood, happy, annoyed or whispering, which the chat model
  chooses. You never see it in the chat.
- **Voices that laugh and sigh (optional):** Higgs Audio v3 and Breeze TTS 2 also laugh, sigh or clear their throat where it
  fits. They are for graphics cards with 16 GB. Breeze takes longer to begin. Their licences allow only research and
  non-commercial use.
- **A voice of its own for each character (optional):** describe it, for example "a woman in her thirties, low and husky
  voice", and the app makes it once.
- **Names said right:** write how a name or made-up word sounds ("Saoirse = Seer-sha"), for one character or for all.
  Stutters and stretched words such as "W-when" or "Sooo" are said as the word, not as letters.
- **Narration:** characters can describe what they do, like in a story: in every answer, only now and then, or never. It is
  shown in italics. You choose who reads it aloud, for everyone or for one character: nobody, the character, or any other
  voice. With voices that have moods, it can follow the mood of the moment.

**Characters**

- **Write, generate or import:** write your own, let the chat model write one from a description, or import character
  cards (PNG or JSON) made for SillyTavern or KoboldCpp. For the chat model you can also give the name, the looks, how they
  talk, who you are to them and what they know; that is kept word for word.
- **Take a character along:** export the whole character to one file, with every picture and the voice made for them, and
  import it on another PC. Or export a card (PNG or JSON) that SillyTavern and KoboldCpp read too. Your conversations and what
  the character remembers about you are not in these files. To go on with a story on another PC, choose "Whole character with
  conversations": that file has them too, and everyone who has it can read them.
- **Gone means gone:** deleting a character also deletes your conversations with them and what they remember about you, for
  good. Only their texts, pictures and voice go to the recycle bin. What was said in scenes with others stays.
- **Pictures (optional, needs Vulkan):** draw a portrait of a character from its description, or draw what is happening in
  the conversation right now, with wishes of your own if you like ("at night, from far away"). Pictures from the chat stay in
  the conversation, and each character keeps all its pictures; click the portrait, in the chat or on the Characters screen,
  to look through them, and choose any one as the portrait. With enough GPU memory the conversation goes on while it draws;
  otherwise it pauses and comes back. Settings choose quality and shape; Best quality needs a graphics card with 12 GB.
- **Pictures from a few plain words:** choose "Something else" and write "old photo of you" or "a black cat". The chat model
  thinks up the rest, so nobody needs to know how to describe pictures. Show it to the character, and it knows that the
  picture is not of now.
- **The same face in every picture:** pictures in the chat keep the face of the portrait. The image models Setup offers keep
  the person in any scene. Which one it takes depends on the graphics card: FLUX.2 klein 4B with 8 GB, FLUX.3 klein with
  12 GB, which follows the words more closely but takes twice as long, and FLUX.2 klein 9B with 16 GB or more, whose licence
  allows only non-commercial use. FLUX.1 Kontext and Qwen-Image-Edit keep the person too. Other models can only start from the
  portrait, which repeats it, so they do that for close-ups and draw every other scene from the words. Turn it off in Settings
  or for one picture.
- **Pictures follow the story:** new clothes, a haircut, glasses or muddy shoes: what changes about a character in the conversation
  is there in the next picture of the moment.
- **Pictures in the story:** tick a box, and the character knows that you took a picture. What is in it the character learns
  only when you show it.
- **Characters send pictures:** ask for a photo or a drawing, by voice or in writing. The character sends one if it wants
  to, never unasked, and knows what is in it. Needs an image model and a chat model of about 4B or larger.
- **Lasting memory:** characters remember facts about you in the next conversation. You can read, correct and clear them, or
  turn it off for a character.
- **Remember this:** point at a message and pin it. The character never forgets it, and you can put it into your own words.
  The notes a character takes in a long conversation can be read and corrected too.
- **About you (optional):** write once what every character should know about you. Each character can be left out of it.
- **Remembering by meaning (optional):** a small model on the processor lets a character recall details of earlier
  conversations when you talk about the same thing again, in other words, and brings up background that fits the talk.
- **Private files:** your characters, pictures and conversations can be sealed so that only Sarunio opens them; see
  [Your data](#your-data).
- **Scenes with several characters:** talk with two to four characters at once, each with their own voice. Whoever you call
  by name answers, otherwise they take turns, or you let them talk among themselves. Each of them remembers the scene
  later, and none of them knows what you told only another one. Pictures and directions work with one character only.
- **They know where you are:** go up to the rooftop together, and the character is there from then on, in what it says and in
  the pictures of the moment. This works best in English; small chat models miss a move now and then.
- **Long conversations and past ones:** older messages become notes, so the character keeps the thread. Go back to an earlier
  conversation, or delete it for good.

![The character editor](docs/characters.png)

**Games**

- **Your characters in a game:** a game on your PC can let you talk with a character from Sarunio, with its voice, its memory and
  your models. It does in the game what you ask it for, knows what is around it, and is heard from where it stands.
- **One to try:** [Gnome Garden](https://github.com/mahhnameisjeff/GnomeGarden), a small 3D garden with two gnomes. It is also the
  example for making a game of your own; see [For games](#for-games).

**Models**

- **Guided first start:** you need to know nothing about models. The app checks the PC, asks four plain questions (your name,
  your language, pictures, voices with moods) and picks models that suit both. The language is already filled in, guessed
  from the language and country set in Windows. It shows size, source and licence before downloading anything.
- **It stays right:** after a new graphics card, a deleted file or another language, the characters use the best of what is on
  the PC, and one sentence in the chat says so. Anything that needs a download is only offered. Models you chose yourself
  are never changed.
- **Plain words:** the Models screen says what each model does and how large it is, not what it is called. Messages do the same.
- **Another model while you talk:** choose another chat model or voice, and the conversation goes on with it at once, with
  everything that was said.
- **For those who know models:** turn on "I choose models myself" in Settings, or choose them yourself in Setup, to see every
  model with its settings, profiles, graphics memory and response times. More options for llama-server, the files of an image
  model that comes in several, and the graphics card to use on a PC with more than one can be set there too.
- **Your own models:** add chat, speech recognition, voice, image and embedding models from files on your PC. They stay where they
  are and are not copied. The app shows whether a model fits your graphics card before loading it, for a chat model beside the
  speech recognition and voice it runs with. If you have some of the files that Setup suggests, put them into the `models`
  folder: they are recognised and not downloaded again.
- **More models to choose from:** the Models screen has a list of chat models and speech recognition from several makers, and
  one of voices, for many languages or for a single one. They say how each would run on your PC and whether it knows your
  language before you download it. Some of them have not been tried with Sarunio yet, and the lists say which.
- **Voices and speech recognition of many kinds:** besides Kokoro, Piper and Whisper, the app takes model files made for
  audio.cpp, for example Chatterbox, CosyVoice, Qwen3-TTS, Parakeet and Qwen3-ASR. It reads from the file which languages a
  model knows, whether it follows moods and whether it can copy a voice. For models that only copy, nine voices come with
  the app.
- **Chat models of many kinds:** the app finds out whether a model thinks before it answers, and turns that off or keeps it
  short, so characters answer at once. Of a large "mixture of experts" model it puts only the experts into RAM, which is
  much quicker than whole layers.
- **Search models of many kinds:** the model that helps characters remember is measured when it is loaded, because each one
  scores differently, and it gets the words its maker trained it with.
- **Image models of many kinds:** Stable Diffusion, SDXL, FLUX, Z-Image, Qwen-Image, Chroma, Krea 2, MOSS-Image, Lens,
  Mage-Flow and many others, from small ones for weak graphics cards to very large ones. The app recognises the version, such
  as Turbo or Lightning, names the other files it needs, and draws with the steps and settings it was made for. Each model
  can have its own sampler, words for every picture and LoRA files. Many of them have not been tried with a real drawing yet.
- **Verified combinations:** a chat model, a speech recognition model and a voice that were checked together are marked as
  verified; the app says when yours were not, or did not pass, and why. See [starter/verified-sets.json](starter/verified-sets.json).

![The list of voices to add, with what each speaks, needs and costs in graphics memory](docs/voices.png)

![Setup asks four plain questions and shows what will be downloaded](docs/setup.png)

## What you need

- Windows 11, 64-bit (x64)
- A graphics card with 6 GB of memory or more is recommended. It also runs on the processor alone, but more slowly.
  AMD, NVIDIA and Intel cards are all used through Vulkan, which comes with their drivers, but only AMD has been tried so far.
  On a Radeon RX 9000 card with AMD's HIP SDK installed, Settings can add a second drawing engine made for that SDK.
  If you have another one, you can help: talk with a character for a few minutes, then open an issue here with the report
  from Settings > About > Show report. It holds no conversations, names or folders, and you see all of it before you copy it
- 2 to 30 GB of disk space for models, depending on what you choose and on the graphics card. For example about 2 GB without a
  graphics card, or 20 GB for everything on one with 12 GB, and 26 GB on one with 16 GB. They can be on another drive than
  the app: choose the folder in Setup, or later in Settings, which can also move the models you have already

## Install

1. Download the file that ends in `-setup.exe` from the [latest release](https://github.com/mahhnameisjeff/Sarunio/releases/latest).
   The other files there are for developers.
2. Run it. It needs no administrator rights. The installer is not signed, so Windows may warn that it does not know the app:
   choose "More info", then "Run anyway".
3. Start Sarunio from the Start menu. It checks the PC, asks a few plain questions and shows what it would download, before it
   downloads anything.

### Without the installer

`Sarunio-…-win-x64.zip` in the same place is a copy that keeps everything in one folder, for example on a USB drive. Unpack it
where you want to keep it, not in "Program Files", and start `Sarunio.exe`.

### Update to a new version

Sarunio never looks for updates, because it does not use the internet by itself. Settings has a button, "New versions", that
opens the download page. Close Sarunio before you update.

- **With the installer:** run the new one. It replaces the program and leaves everything that is yours.
- **From the zip:** unpack the new version into a new folder, not over the old one. Move the folders `data` and `models` from the
  old folder into the new one. If you have added optional parts, also move those folders from the old `tools` that the new
  `tools` does not have. When everything is there, delete the old folder.

**From 0.4.0 or earlier:** since 0.5.0 the engines for drawing and for voices with moods are new, and the old ones no longer work.
Until you have done this, characters speak with the simpler voices, and nothing can be drawn.

- **Pictures:** in Settings, under Optional parts, press Remove at "Draw portraits", then Add. This downloads the image model
  again, or a newer one that suits your graphics card.
- **Voices with moods:** turn on "I choose models myself" in Settings. On the Models screen, remove each voice that says "This
  version has no engine called …". Then press Add at the same ones under "More voices", and "Use this one". Their files stay
  on your disk, so only the engine is downloaded. After that you can turn the switch off again. The folder `qwen-tts` in
  `tools` is not used any more and can be deleted.

A conversation saved by a newer version is not opened by an older one, so that nothing is damaged. The older one says so.

## Build it yourself

1. Install the newest [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), 10.0.400 or later.
2. Put these into the `tools` folder next to `Sarunio.sln`. They are not part of this repository:

   | Folder | What goes in | Where to get it |
   | --- | --- | --- |
   | `tools/llama-server/vulkan/` | Everything from `llama-b13368-bin-win-vulkan-x64.zip` | [llama.cpp, release b13368](https://github.com/ggml-org/llama.cpp/releases/tag/b13368) |
   | `tools/silero-vad/` | `silero_vad.onnx` | [Silero VAD v6.3](https://github.com/snakers4/silero-vad/tree/v6.3/src/silero_vad/data) |
   | `tools/smart-turn/` | `smart-turn-v3.2-cpu.onnx`, renamed to `smart_turn.onnx` | [Smart Turn v3.2](https://huggingface.co/pipecat-ai/smart-turn-v3/tree/f766f81d3cfdf7737ac64aad813d91bbfd56bf93). Optional: without it, every long pause ends your turn |

3. Build and start the app:

   ```powershell
   dotnet run -c Release --project src/Sarunio.App
   ```

   With `-c Debug` instead, the terminal shows everything while the app runs: the JSON that goes to the chat engine and comes
   back, what the engines write themselves, and each step as it begins. That includes whole conversations. The debug log in
   the settings is not affected. Ctrl+C in the terminal closes the app. The engines then write at their highest log level, 5;
   for less, set `LLAMA_ARG_LOG_VERBOSITY` to 3 or 4 before the start.

The first start leads you through choosing and downloading models. You can also pick model files you already have. Files that
you copy into the `models` folder, or into the one you chose, under their original names are recognised, checked and not
downloaded again.

Run the tests that need no models and no graphics card:

```powershell
dotnet test -c Release --filter "Category!=Gpu"
```

They need nothing in `tools` either. GitHub runs them for every change ([build.yml](.github/workflows/build.yml)).

Try single parts without the app:

```powershell
dotnet run -c Release --project src/Sarunio.Cli -- --help
```

Make a copy for other PCs: `scripts/publish.ps1` puts a zip into `artifacts` that runs wherever it is unpacked. It needs
Visual Studio with the C++ workload. If [Inno Setup 7](https://jrsoftware.org/isinfo.php) is in `tools/inno-setup`, it also
makes an installer with the same files. To get it there, run its setup with `/PORTABLE=1 /CURRENTUSER` and choose that folder.

Check whether three models work well together on your PC, and add the result to the list of verified combinations:

```powershell
dotnet run -c Release --project src/Sarunio.Cli -- verify --record
```

## Keyboard

| Key | What it does |
| --- | --- |
| Space (hold) | Talk, or press the button you have chosen with Tab |
| Esc | Stop the character speaking, or keep a message you are changing as it was |
| Up, in the empty text box | Change what you said last |
| Ctrl+H | Hands-free on or off |
| Ctrl+E | Make your next message something that happens |
| Ctrl+D | Make your next message a direction for the character |
| Ctrl+G | The character goes on without you |
| Ctrl+R | Start the conversation over |
| Ctrl+N | New character |
| Ctrl+1 to Ctrl+4 | Chat, Characters, Models, Settings |
| F1 | Help |
| Left, Right | The picture before, the picture after, while one is shown large |
| Mouse back, forward | The screen before, the screen after |

## Your data

Characters, conversations and settings are in the `data` folder next to the app. Nothing in it leaves your PC. Settings shows
where it is.

**Protect my files**, in Settings under Privacy, lets only Sarunio open your characters, pictures, voices and conversations, and
what you wrote about yourself. It is on when you install the app for the first time. Turn it on yourself in the copy from the
zip, and when you already used Sarunio before it could do this.

- Windows keeps the key for you, so you are never asked for it on this PC.
- **Write down the recovery key.** It opens your files on another PC, and here after Windows was installed again or an
  administrator reset its password. Without it they are then lost, and nobody can help. Settings shows it again at any time.
- It keeps out other people who use the PC or get at its disk, and programs that look into the folder. It cannot keep out a
  harmful program that runs under your own Windows account, or somebody at your unlocked PC.
- Turning it off brings the plain files back. Turned on later, it cannot wipe for certain what was on the disk before.

To take your files with you, use **Export everything**: it makes a folder that any program can open, with every conversation as
text. Single pictures have "Save as…". For a backup you can also copy the `data` folder; a protected copy opens with your
recovery key.

The installer works without administrator rights, for one user of the PC. It adds the program, an entry in the Start menu and
one to uninstall it. The installed app saves data, models and added parts in `%LocalAppData%\Sarunio`, apart from the program,
so a new version replaces only the program. Uninstalling asks whether to delete them, and keeps them unless you say so. What
makes the difference is the file `installed.txt` next to `Sarunio.exe`: with it, the app only reads its own folder.

Settings deletes all conversations, and what the characters remember. The optional debug log shows what the models get and
answer; it stays in memory unless you save it.

Only use model files from sources you trust: they are read by complex programs, and a manipulated one could do harm.

## For games

This part is new and may still change. Next to the app is a program without a window, `Sarunio.Host.exe`. It listens, thinks and
speaks, and the game shows the character. [Gnome Garden](https://github.com/mahhnameisjeff/GnomeGarden) shows all of it in a
small game with its source.

The game starts the program with a name of its own for the connection, for example `Sarunio.Host.exe --once --pipe my-game`, and
connects to the named pipe `my-game`. Each line in it is one message in JSON. This is a conversation with the character in the
folder `data/characters/emma`:

```json
{"type":"start","character":"emma","version":1,"isShort":true}
{"type":"abilities","actions":[{"id":"pond","text":"go to the pond"}]}
{"type":"surroundings","text":"You stand at the well. {{user}} is next to you."}
{"type":"say","text":"Go to the pond, please."}
```

Sarunio then says what it loads, what the character says and does, and how loud each sentence is over time, so that a mouth can
move to it. [Messages.cs](src/Sarunio.Bridge/Messages.cs) explains every message. A game made with .NET, such as one for Godot, can
use the project `src/Sarunio.Bridge` as it is; it needs no packages.

- **Where the program is:** in `%LocalAppData%\Programs\Sarunio` after the installer, unless another folder was chosen, or in the
  folder of the unpacked zip.
- **One at a time:** the app has to be closed while a game talks with a character, because only one of them can use the graphics card.
- **Kept like any other conversation:** what is said in a game is in the app afterwards, and the character remembers it.
- **Only on this PC:** the connection is no network port, and only programs of the same Windows user can use it.

To try it without a game, with the source: `dotnet run -c Release --project src/Sarunio.Cli -- connect emma`.

## How the code is organised

| Project | Job |
| --- | --- |
| `src/Sarunio.Core` | The conversation, characters, model library and everything else that is neither an engine nor a screen |
| `src/Sarunio.Backends.*` | One engine each: chat, speech recognition, voices, speech detection, images |
| `src/KokoroPronunciation` | A small program of its own that knows how Kokoro voices say a text, under the GPL v3 |
| `src/Sarunio.Drawing` | A small program of its own that draws, so that the app goes on when the engine for pictures stops |
| `src/Sarunio.Onnx` | What the engines for ONNX models share |
| `src/Sarunio.App` | The Windows app (WPF) |
| `src/Sarunio.Host` | Conversations without a window, for games |
| `src/Sarunio.Bridge` | The messages between a game and Sarunio, for games made with .NET |
| `src/Sarunio.Cli` | A command line tool to try any part |
| `tests` | The tests |
| `docs` | The pictures in this file |
| `starter` | The suggested models with their sources and licences, the verified combinations, two example characters, and nine voices for models that copy one |

A new engine is a new `Sarunio.Backends.*` project. The app finds it by itself.

## Work by others

This repository holds no models, voices, pictures or programs made by others. The build fetches libraries from NuGet, and
the app downloads models and optional parts from their makers when you choose them. Each comes with its own licence.

| Project | Used for | Licence |
| --- | --- | --- |
| [llama.cpp](https://github.com/ggml-org/llama.cpp) | Chat models | MIT |
| [Qwen3-Embedding](https://huggingface.co/Qwen/Qwen3-Embedding-0.6B-GGUF) | Remembering by meaning; optional | Apache 2.0 |
| [Whisper.net](https://github.com/sandrohanea/whisper.net) | Speech recognition | MIT |
| [Kokoro](https://huggingface.co/hexgrad/Kokoro-82M) | Quick voices in 8 languages, as files from [KokoroSharp](https://github.com/Lyrcaxis/KokoroSharp) (MIT) | Apache 2.0 |
| [MisakiSharp](https://github.com/Lyrcaxis/MisakiSharp) | How Kokoro voices say a text; runs as a separate program | Apache 2.0, with parts under GPL v3 |
| [audio.cpp](https://github.com/0xShug0/audio.cpp) with [Qwen3-TTS](https://huggingface.co/Qwen/Qwen3-TTS-12Hz-1.7B-CustomVoice) and [VoxCPM2](https://huggingface.co/openbmb/VoxCPM2) | Voices with moods, voices made for each character, and other voice and speech recognition models; optional. The nine voices in `starter/voices` were made with VoxCPM2 | Apache 2.0 |
| [Silero VAD](https://github.com/snakers4/silero-vad) | Noticing when someone speaks | MIT |
| [Smart Turn](https://github.com/pipecat-ai/smart-turn) | Telling a pause to think from the end of a sentence | BSD 2-Clause |
| [ONNX Runtime](https://github.com/microsoft/onnxruntime) | Running voice models | MIT |
| [stable-diffusion.cpp](https://github.com/leejet/stable-diffusion.cpp) | Pictures; optional, runs in a separate program | MIT |
| [WPF UI](https://github.com/lepoco/wpfui) | The look of the app | MIT |
| [NAudio](https://github.com/naudio/NAudio) | Microphone and loudspeaker | MIT |
| [SQLite3 Multiple Ciphers](https://github.com/utelle/SQLite3MultipleCiphers) | Keeping conversations, sealed when you protect your files | MIT |
| [espeak-ng](https://github.com/espeak-ng/espeak-ng) | Piper voices; optional, runs as a separate program | GPL v3 |

The suggested models and their licences are listed in [starter/starter-models.json](starter/starter-models.json).
You are responsible for having the right to use any model, picture or character card that you add yourself.

Product names belong to their owners. Sarunio is not connected with or endorsed by any of these projects.

## Licence

Sarunio is free to use, change and share, for people and for companies. Selling it is not allowed, and neither is selling a
product or service that is mostly Sarunio, such as paid hosting or paid support for it.

In legal words: Sarunio's own code is under the [MIT licence with the Commons Clause](LICENSE). The source is open to
everyone, but because of the ban on selling this is not "open source" in the official sense.

One part is under another licence: the program in `src/KokoroPronunciation` is under the [GPL v3](src/KokoroPronunciation/LICENSE.txt),
because a library in it contains work under the GPL. The app only starts it and exchanges lines of text with it.

Models, libraries and optional parts made by others keep their own licences, as described above.
