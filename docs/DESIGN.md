# LiveSubs design

LiveSubs listens to what the PC is playing, writes down the speech, translates it and shows it as subtitles on top of
everything, like YouTube or a film. Typical use: a German video, English subtitles. Everything runs on the PC; free, no account.

What it must do (these come first):
1. On-screen subtitles that can be moved and look like normal YouTube/film subtitles.
2. Option to also show the original language, with the translation **under** it.
3. Option to lock the place and make the subtitles click-through.
4. The translation can be read back in the program (history).

## Facts measured on a six-core desktop PC with a middle-class graphics card (other programs busy)
- Parakeet Ultra int8, sherpa-onnx, CPU: German WER 5.1 % on 60 FLEURS clips. Decode: 3 s window 0.25-0.45 s, 6 s 0.45-0.8 s,
  12 s 0.9-1.1 s. The app uses 2 threads: 3 make a decode 15-30 % faster but keep one more core busy, 4 are no faster than 3.
  Tokens carry a leading space at word starts; Timestamps and Durations are seconds. No confidence values exist.
- Hy-MT3-1.8B Q4_K_M on llama-server Vulkan: median 255 ms, p90 430 ms per long sentence; quality good, slang fine.
  The first prompt of each small size (4-64 tokens) stalls 1-2 s while the driver compiles shaders: warm up with several
  prompts of different lengths, both with a cached and with a fresh prefix.

## Classes and constructors (fixed, others rely on them)
```
LiveSubs.Core.Live
  LiveSegmenter(ISpeechEngine engine, IVad vad, LiveSegmenterOptions options) : ISegmenter
  LiveSegmenterOptions { string? Language; ... tunables }         TextFilters (static)
LiveSubs.Core.Speakers
  SpeakerTracker(SpeakerOptions)                                  pure: voice prints in, numbers of people out
  SpeakerListener(Func<IVoicePrints> open) : IDisposable          its thread; Hear(AudioChunk), Follow(CaptionUpdate), event Found
LiveSubs.Core.Pipeline
  SubtitlePipeline(IAudioSource, ISegmenter, ITranslator, PipelineOptions, SpeakerListener? = null) : IAsyncDisposable
     Task RunAsync(CancellationToken); event Action<SubtitleLine> LineChanged; event Action<string> Problem;
     event Action<(long Sentence, int Speaker)> SpeakerFound (only for sentences whose final line is out)
     string? TranslationTrouble (null when fine); event Action TranslationIsBack
     PipelineOptions { string? From; string To; SubtitlePace Pace }
  SubtitlePresenter(PresenterOptions, Func<TimeSpan> clock)       pure state machine: which text is on screen now
     void Push(SubtitleLine); PresenterFrame Tick();   PresenterFrame(string Original, string Translation, bool Visible, bool Growing)
                                                                 { long Id; IReadOnlyList<EarlierSentence> Earlier }
  LineBreaker.Break(string text, Func<string,double> measure, double maxWidth, int maxLines) -> IReadOnlyList<string>
LiveSubs.Core.Languages  static table: Code, EnglishName (Whisper + Hy-MT3 codes); Parakeet set
LiveSubs.Engines.Audio
  LoopbackSource(AudioSourceSpec spec) : IAudioSource             WavFileSource(string path, bool realTime) : IAudioSource
  SoundSources.Apps() -> IReadOnlyList<SoundApp(string Exe, string Title)>;  SoundSources.Devices() -> (Id, Name, IsDefault)
LiveSubs.Engines.Speech
  ParakeetEngine(string modelFolder, int threads = 2) : ISpeechEngine
  WhisperEngine(string modelFile) : ISpeechEngine                 SileroVad(string modelFile) : IVad
  VoicePrints(string modelFile) : IVoicePrints
LiveSubs.Engines.Models
  ModelStore(string root) : IModelStore     ModelCatalog (static packs: ParakeetUltra "parakeet-ultra", WhisperTurbo "whisper-turbo",
  HyMt3 "hy-mt3"; static Task<ModelPack?> MozillaPackAsync(from, to, cacheFolder, ct) "mozilla-<from>-<to>")
LiveSubs.Engines.Translate
  LlamaTranslator(string llamaFolder, string ggufFile) : ITranslator   static bool HasUsableGpu(string llamaFolder)
  BergamotTranslator(string modelFolder, string? pivotFolder, string from, string to) : ITranslator
  FallbackTranslator(ITranslator first, Func<CancellationToken,Task<ITranslator?>> second) : ITranslator
LiveSubs.Engines.Storage
  SettingsStore(string file) { AppSettings Load(); void Save(AppSettings) (debounced by caller, atomic) }
  HistoryStore(string dbFile) : IHistoryStore
LiveSubs.App
  Overlay/OverlayWindow, Overlay/OverlayController(AppSettings, ...), Hotkeys/HotkeyService, MainWindow, SetupWindow,
  Services/EngineHost (builds and runs the pipeline from settings), Services/Log
```
Two small models and the llama.cpp folder ship next to the exe: `<app>\assets\silero_vad.onnx`, `<app>\assets\voice-prints.onnx`,
`<app>\llama\llama-server.exe`.
For development the script `tools\fetch-native.ps1` fills `third_party\` and the App project copies from there.

## Live segmentation
- VAD 512-sample frames, threshold 0.3 on levelled sound, 250 ms minimum speech, 800 ms pre-roll. VAD gates decoding, never removes audio mid-speech.
- One decode at a time, never queue, always newest audio. First decode after 1.0 s of speech, then every max(500 ms, 1.2 x last decode).
- As soon as the voice stops for 150 ms, decode at once with 300 ms of zeros behind it. While the silence goes on nothing is decoded
  again; if it lasts, this result is the final one. If the voice comes back, it was an ordinary decode. If the rest of the silence is
  louder than 3 % of the speech before it, there may be a softly spoken last word in it, so everything is decoded once more.
- Window = cut point minus 1.5 s left context, to now. Ignore words ending before lastCommit + 0.08 s, then drop a repeated
  1-5 word run at the seam. (1.0 s left context is a little faster but gave more wrong words.)
- When people talk over each other Parakeet sometimes leaves out a stretch it had before, or hears nothing at all. A hole of 0.8 s where
  the last decode had two words or more gets them back (not for Whisper: there it rather means that they were made up).
- Commit the longest word prefix shared by two decodes in a row (compare lower-case without punctuation), not words ending
  within 0.4 s of the window end. The rest is the tail. When both decodes heard a sentence end at the same moment and the next
  sentence begin, everything before it is committed even if the two differ.
- A full stop that two decodes in a row put behind an already committed word is taken over: "das raus, Nein" becomes two sentences.
- End a sentence, first match wins: (a) committed . ? ! with at least one word after it, guarding "z. B.", "Dr.", "3.", "usw." etc.;
  (b) two decodes in a row heard the full stop, the first with 100 ms of nothing after it and the second with 800 ms:
  music, noise or a second voice often hide the silence from the voice detector. (500 ms is 0.2 s sooner, but people stop to think
  and Parakeet puts a full stop there: almost twice as many sentences were cut in the middle.)
  (c) 600 ms of silence: commit all, and end the sentence if it has a full stop, else wait up to
  1.5 s for more; (d) open sentence over 9 s: cut at the last committed comma; (e) over 12 s: at the largest gap >= 150 ms;
  (f) over 14 s: at the last committed word.
- Gap check: VAD speech >= 1.5 s with no words in it -> decode that span alone once with 0.5 s margins.
- Reject loops (1-6 word run 3+ times in a row, or > 8 words/s). Whisper also needs the known "Untertitel ... Amara.org / ZDF /
  Stephanie Geiges", "Copyright WDR", "Thanks for watching" phrase filters.

## Measuring speed
`LiveSubs.Bench speed <clip.wav> ...` plays clips through the real segmenter, planner and presenter on a clock of its own. A decode and
a translation take a time worked out from their length, and the answers of the real engines are kept on disk, so the same settings
always give the same numbers and two settings can be compared (`+` starts the next set). Always use `shifts=3`: where the windows
happen to fall changes a single run by some tenths of a second.

Four German TV clips, 3 shifts each, before and after the pause, full stop and two-drafts rules above:
| | before | after |
|---|---|---|
| finished translation after the end of the sentence: middle, average, 9 of 10 within | 2.4, 2.8, 4.8 s | 1.7, 2.1, 2.7 s |
| each right word on screen to stay, after it was said: middle, average, 9 of 10 within | 2.4, 2.9, 5.4 s | 2.0, 2.5, 4.6 s |
| translated words shown and taken back again, of about 1440 | 1295 | 579 |
| longest time a translation stood still while its original went on by three words or more | 3.9 s | 3.2 s |
| wrong words | 5.1 % | 5.4 % |
| lines that end in the middle of a sentence | 11 of 133 | 20 of 146 |
| finished lines gone before they could be read, with the presenter of that time | 101 of 133 | 107 of 146 |
| part of the time a decode runs | 71 % | 75 % |

On a slower PC (`slow=2` and `2.5`) the finished translation comes 0.4-0.9 s sooner in the middle, and the slowest tenth as late as before.
Leaving out the decode in a short pause there, to save time, made the finished translations later and gained little else.

## Translation and display
- The sentence is the unit: the whole open sentence is translated again when its text changes, at most every 500 ms (Fast) or
  900 ms (Steady). Drafts: latest wins, a newer draft replaces a waiting one. Finals: FIFO, never dropped, sent before drafts.
- A translated word is shown once two drafts in a row have it in the same place, and it stays until two drafts agree on another one:
  German verbs come late, so a single draft is often wrong. The first draft of a sentence has nothing to agree with; Fast hides its
  last 2 words, Steady its last 4 (one more in later drafts, or the sentence would begin later). When the original is three words ahead and no two drafts agree on anything new, the newest
  draft is shown in the same way: without this the text could stand still for 10 s on a slow PC. The same when two drafts are six
  words apart (slow PC, Whisper), or agree only on a few words where a long line stands. When the speaker pauses and all
  words are committed, the whole translation is shown.
- A translator that can (`ITranslator.GoesOn`: Hy-MT3, by beginning its answer for it) goes on from the words on screen, except for the last 3
  (5 in the final). New words after them are shown at once; to change some, two drafts have to agree. When the recogniser corrected an
  earlier word, or cut the sentence, only the share of the translation up to there is kept.
  From and to languages whose verb comes last (`Languages.VerbComesLast`: Japanese, Korean, Turkish, Hindi ...) it begins anew each time: there the end
  of a sentence decides how its translation begins. For German the price is that a sentence that turns round at its end is sometimes worded less well.
  Measured with `LiveSubs.Bench speed`, five German clips, 3 shifts each, against beginning anew each time (`anew=1`): translated words
  shown and taken back 371 against 760 of about 1760, a right word on screen to stay 1.90 against 2.06 s after it was said (average 2.05 against 2.48),
  finished translation (1.68 s) and first words (1.96 s) the same. Read speech gains most; in free speech the recogniser corrects itself more.
  Quality, `LiveSubs.Bench steady`, 120 FLEURS sentences: chrF 67.4 against 67.7, BLEU 39.2 against 40.5. All of this is German to English only. Keeping every word on screen
  would end the corrections, but costs 2 points of chrF and 5 of BLEU. Leaving out the newest words of the original made finals 0.16 s later.
- Hy-MT3: user message only, temperature 0, repeat_penalty 1.05, max_tokens 200. Plain prompt:
  `Translate the following text into English. Note that you should only output the translated result without any additional explanation:\n\n{text}`
  Never add the sentences before as background: in real speech the model sometimes translated those instead.
- Same From and To: no translation, pass text through.
- On screen: original on top (1 line, 72 % size, light grey, newest part), translation under it (2 lines, 42 characters or so).
  Both from the same sentence, the live one, whose place at the bottom never moves.
- Roll-up: when the next sentence has a translation, the finished one moves up and stays above it, translation only, a little
  quieter. So nobody has to read faster because the next person speaks, and the live sentence does not wait. Measured with
  `LiveSubs.Bench trace` and `replay`, for one reader at 20 chars/s who finishes the oldest sentence before the next: in four
  real clips 16 of 43 sentences used to leave too early, now 1; in made-up quick dialogue 71 of 410, now 2. A slower reader
  still misses some (at 15 chars/s 19 of 43 against 35).
  - Reading time counts for the words as they are: a final that changes a word gives time again from that word on, one that equals
    the draft does not. It counts for one sentence at a time, the oldest first. An earlier sentence stays for 14 chars/s, but may go after 20 chars/s when its place is needed.
  - At most 2 earlier lines, each sentence on its own line. Only the top one goes, and nothing ever moves down.
  - When both lines are taken by sentences not read yet, the next one waits, until 3 s after its translation came; then the
    oldest is given up. So the waits do not add up when many finals come at once, after the translator was stuck for example;
    then each is live for 0.3-0.5 s at least.
  - A final that is late: after 1 s the next sentence goes on (its original), the unfinished one moves up and is corrected there.
    Without a final it is given up after 5 s; the history still has it. A draft that was hidden already is not shown above
    before there is news.
  - Of a long sentence only the last 2 lines are on screen, as they grow; its start was readable as a draft, but
    a late correction of the start is seen only in the history. When a text has so many new words that some would never be
    on those 2 lines (few drafts, or it had to wait), it is cut after 2 lines and the rest follows like a sentence of its
    own. Both parts are still corrected; the cut stays after the same number of words.
  - Everything goes away 2.5 s after speech stops, 7 s at most without news, but not before it was read.

## Calm text
What disturbs a reader is text that moves or changes while it is read. So, in this order: change less, move less, and let the rest happen softly.
- Every line has a fixed place: from the bottom two lines for the live translation (it always begins in the upper one, a second line comes
  under it), the original above them, then up to two lines for earlier sentences. Nothing is pushed away while somebody speaks.
- Once sentences come in pieces they all begin at the same left edge (right edge for Arabic and Hebrew). Text that only comes complete is centred.
- While a sentence grows, `LineBreaker` never moves a word that is drawn to another line. When earlier words change, lines still begin with the words they
  began with, if they fit. Lines are only made anew when the text fits on one line, when most of it changed, or when a finished text then fits completely.
- `SubtitleView` compares the words before and after (`WordMatch`; punctuation and capitals do not count). What stays is not touched.
  New words fade in (120 ms). A corrected word fades out (100 ms) before the new one comes; words after it move aside together (200 ms), and
  only if all go the same way, otherwise they fade as well. Nothing flies from line to line, and new letters are never drawn over old ones, whichever
  sentence those belong to: what is new waits for letters that fade, words that move aside and lines that still glide through its place
  (`Words_are_never_readable_over_each_other` tries that with random changes). The box stays when the next text comes to the same place.
- A finished sentence glides up once (300 ms, slow at both ends) and the next one fades in when it is out of the way. When a third line begins,
  the second glides up into the first in the same way.
- Counted with `LiveSubs.Bench calm` on the clips above, for each 100 words, before and after the translator goes on from what is there: words taken back
  20.1 and 15.8 (read already: 8.9 and 6.5), the same word pushed sideways 21.5 and 8.3, moved to another line 4.2 and 3.1. What is left comes from the
  recogniser, which corrects itself or ends a sentence elsewhere.
- Every movement can be sent somewhere else on the way and goes on from where it is (`Glide`), so nothing jumps when news come quickly.
- The Movie look is drawn into a picture once for each new line, because its outlines cost too much 60 times a second. While nothing moves nothing is drawn.
  Cost with a change every 0.4 s: 0.05-0.1 processor cores more than without movement.
- "Smooth changes" off: everything at once, the places stay the same. Animations off in Windows: only fades.

Where this comes from: in a Google study with 123 readers (CHI 2023, "Modeling and Improving Text Stability in Live Captions") captions whose
words keep their place and fade in were liked best; Klein and Bederson (2005) found half the reading errors with a 300 ms scroll, and 500 ms
no better; Arivazhagan et al. (2019, "Re-translation Strategies for Long Form, Simultaneous, Spoken Language Translation") let the translator
go on from the words on screen, which is how there is less to correct at all (next to last rule under "Translation and display").

## Who is speaking
- Nobody waits for it. `SpeakerListener` has a thread of its own with low priority; it keeps the last 30 s of sound, follows the
  captions and tells the pipeline a number: 1 for the first person heard, 2 for the next, 0 when nobody can tell. The number goes
  along with the next line; when the final line is out already it comes as `SpeakerFound`, and the screen and the history are
  corrected. When the PC cannot keep up, guesses for growing sentences are skipped, finished sentences are not.
- A sentence is looked at after 0.6 s of speech, each time it has doubled, and when it is finished; never more than its last 6 s.
  That is about 2 s of sound to look at for each second heard.
- The voice print is a list of numbers from a small model (WeSpeaker CAM++, 28 MB, ships with the program). It hardly depends on
  the language: German readers got 0.68-0.93 for the same person and 0.19-0.26 for two; 0.34-0.5 is the limit.
- `SpeakerTracker` compares it with the average of everybody heard so far. Alike enough: that person. Not alike, and at least 1 s
  of speech: somebody new. Shorter: whoever is most like it. Only finished sentences are learned from. Numbers begin at 1 with each Start.
- The first person has the colours of the settings, so with one speaker nothing looks different. The others get colours of their own.
- Right colour, on live captions of English conversations from VoxConverse (debates, news, talk shows, 2.5 min each): 97.8 % of the time and
  95.4 % of the sentences on the 10 clips it was tuned on, 96.6 % and 92.6 % on 5 others. The model learned from YouTube too, so some of
  the voices may be known to it. A sentence that two people share counts for the one who speaks longer.
- Cost, German clips in real time through the whole chain, 6 runs with and 6 without: finished translation after the end of the sentence
  1.78 against 1.77 s, first words after its start 1.96 against 2.01 s, 0.04 processor cores and about 80 MB of memory more.
- Compared: six models on pieces of these conversations. Mixed up at 1 s / 2.5 s of speech: CAM++ 5.5 / 1.0 %, ResNet34 LM
  about the same but takes more than twice as long, TitaNet and ERes2Net need twice the memory, CAM++ LM and CAM++ of 3D-Speaker are worse when short.

## Overlay
- Transparent topmost window, WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW, never takes focus, sized to the text. Every line has a fixed
  place in it, see "Calm text". Position saved as monitor name + fractions, applied in physical pixels, clamped to a visible place.
- The window also has room for the 2 earlier lines above. Where the screen has none (subtitles near the top) they are left out,
  and a finished sentence keeps its place until it is read, though the next one waits 3 s at most. In the
  replays a reader at 20 chars/s still gets nearly everything there (4 of 43 and 10 of 410 leave too early), a slower one
  does not (at 15 chars/s 38 of 43).
- Unlocked: thin frame, near-transparent fill so it can be grabbed anywhere, sample text when nothing is said, side handles for
  width, small bar: Lock, Original on/off, smaller, bigger, hide. Locked: no frame, WS_EX_TRANSPARENT, clicks go through.
  Unlock with hotkey, tray or main window; the first lock says so.
- Looks: YouTube (box per line, black 75 %, rounded a little) and Movie (white with black outline and soft edge, no box).
- Re-assert topmost on foreground change and every 2 s. PerMonitorV2.

## Updates
- `GitHubUpdates` reads the public list of releases without a login, takes the highest `vX.Y.Z` that is no draft or pre-release and
  has `LiveSubs-Setup-X.Y.Z.exe` with a SHA-256 from GitHub. The download must have exactly that size and hash, or it is deleted.
- `UpdateViewModel` is the one state behind the bar in the main window and the row in Settings. It looks 15 s after the start and then
  once a day; a failure of that look is only in the log. Nothing is downloaded or installed without a yes.
- The installer is started while LiveSubs still runs, so when it cannot be started nothing is lost. Then LiveSubs saves and closes; the
  installer waits up to 15 s for its mutex (`/UPDATE=<name>`), installs into the same folder (`/DIR`) and starts it with `--updated`. If
  it is cancelled or fails, it starts the old one again. Its log is `updates\install.log` next to the settings.
- Trying it out: `build.ps1 -TryOut -Version 0.9.1` makes an installer with another name and identity, and `LIVESUBS_UPDATE_SERVER`
  names a server on this PC (`http://127.0.0.1:...`) that answers in the place of GitHub. Together with `LIVESUBS_DATA` nothing touches the LiveSubs
  that is really used.

## Words in the app
Short everyday English. No engine names on the main screen. "Start", "Stop", "From", "To", "Show original", "Lock subtitles".
