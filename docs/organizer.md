# Organizer

Organizer is a Lightspeed program that works like a notebook, very fast and accessible: one store of items, ranked by what the user is thinking about rather than filed in a hierarchy. It is meant for anything from lecture notes to task management. `architecture.md`, section 1, says how the code is put together; this file holds the design and its reasons.

Section 1 is an overview. Section 2 lists the decisions. Sections 3 to 8 are the design those decisions add up to, with the reasoning. Section 9 is where the build settled something the design left loose, or departed from it.

## 1. Overview

The organizer holds systems. A system is a collection of items, and the organizer has a small embedding model and a vector store over them.

An open system has two widgets.

1. **The sort list**, conveyor-belt style. The user types concepts into it, and it sorts the items by their salience to those concepts. A comma separates concepts. The comma, and any spaces next to it, are not part of a query. Ctrl+Backspace clears every concept the user is thinking about, and concepts are also removed automatically after a while. Enter on an item opens it. An item can hold notes, any number of files (Enter and Shift+Enter open them, as in Explorer), and Todoist-style calendar information.
2. **The Add box**, a standard edit field. Enter adds an item and leaves the user in the box to add another. Commas separate concepts here too. A naive language parser recognizes concepts that set a priority, a date, or a time ("tomorrow 2 pm", "this saturday all day", "every friday"). Those concepts are not embedded or stored as text: they become the item's metadata. The parser must forgive common mistakes ("tomorow", "high priorety"), because many blind people learn words by ear and spell phonetically.

Items need not carry a priority or a date, so one big system works, and so do separate systems for separate things.

Opening the organizer for the first time creates an untitled system, and Ctrl+N makes a new one. Closing autosaves the system if it has been saved before, unlike other programs. The same system cannot be open in two organizer instances at once; a lock dictionary on the factory enforces this. If the last system the user was in was a saved one, it opens again next time.

## 2. Decisions

1. **Completion.** Completing a recurring item moves it to its next occurrence, as Todoist does. Completing any other item moves it to an archive.
2. **The empty belt.** With no concepts, the list is in agenda order: overdue, today, upcoming, then recently touched.
3. **A cap on results.** Each system sets how many items the list shows at most; the default is 200. A system holding a whole degree's notes can have tens of thousands of items, and a list of all of them helps nobody.
4. **Concepts decay.** A concept's weight halves at a fixed half-life, and the concept is dropped when its weight falls below a threshold (section 4.2). The half-life is a per-system setting, beside the result cap: in a notebook-style system even the longest-lived concept might last only fifteen seconds.
5. **Decay never moves the list under the user.** Weights fall all the time, but the list is re-ranked only on the user's next input or when focus arrives on the list. The order changes only because of something the user did.
6. **The parser works in the query too.** "tomorrow, physics" in the sort list filters or boosts on the date rather than embedding the word "tomorrow". The same goes for priorities.
7. **One system, one instance.** Opening a system that is already open switches to the instance holding it (`Shell.Activate`) instead of refusing. The factory's lock dictionary covers one process. An OS file lock on the system file covers two, such as a Debug shell and a Release shell running at once.
8. **Nothing is lost on close.** A system is a SQLite file, and every change is written as it happens. An untitled system is a file in the program's `DataDirectory` until the user names it, so closing one keeps it rather than asking. Saving means giving it a name and a place. A system the user never names is named for the date and time it was saved, such as "Oct 26 09:11".
9. **No vector database.** Ranking is an exact brute-force scan (section 4.1), with vectors stored as int8.
10. **Set-to-set scoring and a lexical score.** A query is scored against an item concept by concept, combined by a weighted power mean (section 4.3), and blended with a character-trigram score by reciprocal rank fusion (section 4.4).
11. **Embedding is a shell service.** It goes into Core like `AudioService` from the start, rather than inside the program. Other programs are expected to want it almost at once. A global setting chooses the default embedding model for every program. A system may set its own model; otherwise it uses the global default.
12. **Tests.** Inference sits behind an `IEmbedder` interface. The suite uses a deterministic fake, plus one real-model test that returns early when the model is absent, the way `RcloneTests` does.
13. **Our own parser.** A small grammar of our own rather than a library (section 6). A concept becomes metadata only if the grammar consumes every token in it. Misspellings are corrected against the grammar's vocabulary by edit distance and by a phonetic key.
14. **The calendar model** is a subset of RFC 5545's recurrence rules, in local wall time with a time-zone id, and all-day items are dates rather than times (section 7).
15. **The first version also has** relative dates and wider recurrence ("in 3 days", "every other week", "until december", "weekdays"), durations ("for 2 hours"), and reminders ("remind me 10 minutes before").
16. **Concepts are typed straight into the sort list.** No edit box sits above it. This loses typeahead, which is fine: the concept being typed gets the trigram score, which behaves like typeahead or better.
17. **Notes are never embedded.** Only an item's concepts are. So a note is the place for points about an item, such as a calendar item's details, that should not become items of their own and push it down the ranking.
18. **It lives in the lscs repository**, at `repos/lscs/Organizer`, like Puzzle Set, rather than in a repository of its own like Road and Slate. It is well contained, and close to the core of what Lightspeed is meant to be.
19. **The item's line** is its content concepts, then its date, time, and priority, tersely: "something, tomorrow 5 pm medium", "something, next tuesday low", "something, aug 4 2027 high" (section 3.1).
20. **Typing into the belt** re-ranks at once and puts the cursor on the top item, which is spoken only if it changed (section 3.2).
21. **Metadata concepts in a query filter** rather than boost (section 4.5).
22. **Three priorities:** low, medium, and high, also typed as p3, p2, and p1.
23. **"next friday" is the Friday after the coming one**, always, and "until december" means until 1 December (section 7, item 5). The rule may feel odd at first, but a rule that never varies becomes a habit.
24. **A double quote toggles raw mode** (section 6.2): inside it, commas do not split and the parser does not apply. The quotes themselves are not stored. Single quotes are apostrophes.
25. **The archive** is reached both by an "archived" query filter and by a command.
26. **The system settings page** is a dialog, opened from a command in the palette. Its shortcut is Ctrl+Comma, the mainstream settings combo; Ctrl+P was wanted but is Media Player's global Play / Pause.
27. **The default model is bge-small-en-v1.5**, without the query prefix, since the organizer compares short texts with short texts. On benchmarks it is about ten points better than all-MiniLM-L6-v2 at retrieval and about three at sentence similarity, for twice the inference time, which is still a few milliseconds.
28. **The concept being typed has a vector too.** It is embedded on each keystroke that changes it, a few milliseconds. Query concepts own their vectors and drop them when they go; only item concepts' vectors are stored in the system. A committed concept with no vector, because the model was not ready, or with another model's, gets one at the next rank. Half a word's vector is mostly noise, so two rules hold the meaning score back while a word is typed (section 4.4).

## 3. Systems and items

A system is one SQLite file (Microsoft.Data.Sqlite). It holds the items, their concepts, notes, file links, the calendar fields, the archive, the system's settings, and the concept vectors as blobs, one per text and model: two items that say "physics" share one vector, embedded once, and a query concept an item already says is found there without the model. The key is the text lowercased with its spacing collapsed, since both models are uncased. Vectors no concept uses are dropped when the system opens. It is one file to back up or copy between machines, and SQLite handles crash safety. Every add, edit, completion, and archive is written when it happens, so "autosave on close" is a property of the store rather than an action.

The system also stores the name of the model its vectors came from. The concept text is always kept, so a change of model, global or per system, is a re-embed when the system opens, not a migration. Re-embedding ten thousand short concepts takes a few seconds, so it runs on a worker and the list ranks lexically until it is done.

An item is:

- its content concepts, the text as typed with the metadata concepts taken out, each with a vector;
- its metadata: priority, date or time, recurrence, duration, reminders;
- notes, never embedded;
- file links, any number;
- whether it is archived, and when it was last touched, for the agenda order.

The lock dictionary maps a system's full path to the instance holding it. It is the program's own object pointing at its own instances, so it is outside the push-nothing rule (`architecture.md`, section 4.7). An entry must still be removed in the instance's `Closed` handler, or the dictionary keeps a closed instance alive and the teardown test catches it. A reload happens only with no instance open, so the new generation's factory starting with an empty dictionary is correct.

The last system opened is remembered in the program's settings document, as a path. If the file is gone, the organizer opens an untitled system and says why.

### 3.1 The item's line

The line is the content concepts as typed, joined by commas, then the date, the time, and the priority, separated by spaces. Any of the three may be missing:

    something, tomorrow 5 pm medium
    something, next tuesday low
    something, aug 4 2027 high
    something

A date is read in the parser's own words, with the parser's own meanings, so what is heard can be typed back and means the same:

    days ahead 0          today
    days ahead 1          tomorrow
    days ahead 2 to 6     the weekday name ("friday")
    days ahead 7 to 13    "next" and the weekday name
    otherwise, this year  month and day ("aug 4")
    otherwise             month, day, and year ("aug 4 2027")
    1 day ago             yesterday

A recurring item reads its rule rather than its next date ("every friday 9 am"). Whether it should also read the next date is still to be settled by use.

### 3.2 Typing into the belt

The sort list takes printable keys straight into the concept being typed.

- **Typing** adds to the current concept, ranks with every committed concept plus this one, and moves the cursor to the top item. If that is the item the cursor was already on, nothing is spoken, on purpose: an unchanged top item means the keystroke changed nothing worth hearing. Only a different top item is read. With nothing matching, "No results" is read.
- **A comma** commits the current concept, which is then embedded.
- **Backspace** with text in the current concept deletes one character as usual. With the current concept empty, it deletes the whole of the last committed concept.
- **Ctrl+Backspace** clears every concept.
- **A double quote** toggles raw mode, spoken as "raw on" and "raw off" (section 6.2).

## 4. Ranking

### 4.1 Brute force

The store is one flat array of normalized vectors, one per concept, loaded when the system opens. A query scores every one:

    score(q, v) = dot(q, v)      // cosine, since both are normalized

At 100,000 concepts and 384 dimensions this is about 38 million multiply-adds, a few milliseconds on one core with SIMD (System.Numerics.Tensors). The results are exact and come out the same every time, with no index to build, corrupt, or tune. An approximate index (HNSW) earns its place at about a million vectors, which is decades of notes.

### 4.2 Decay

    weight(concept) = 0.5 ^ (age / half_life)
    drop the concept when weight < 0.1

With a half-life h, a concept is dropped after about 3.3h. The newest concept counts most and older ones fade, the same shape as `RecencyService`'s frecency. `Math.Pow` is fine here: unlike Puzzle Set, nothing about ranking has to match between machines.

### 4.3 Scoring a set against a set

Averaging the query's vectors into one is wrong: the mean of "thermodynamics" and "exam" lies somewhere that matches neither well. Both sides are already sets of concepts, so each query concept finds its best match in the item, and the matches are combined. This is close to ColBERT's late interaction:

    for each query concept q, with weight w_q:
        s_q = max over the item's concepts c of max(floor, cos(q, c))
    score(item) = ( sum of w_q * s_q ^ p  /  sum of w_q ) ^ (1 / p)

With p = 1 this is a weighted average and behaves like a soft OR. Below 1 it punishes an item that misses one concept badly, which behaves like a soft AND: items about both concepts rank above items very much about one of them. Start at p = 0.5 and tune by feel. The floor (say 0.01) keeps a slightly negative cosine from breaking the power. One concept alone is plain cosine.

### 4.4 The lexical score

Small embedding models are weak on exact tokens: course codes, names, numbers ("CS201", "Dr Okafor", "room 4"). Each concept also gets a character-trigram score: the overlap of the query concept's trigrams with the item concept's, which also tolerates misspellings. The two rankings are fused by reciprocal rank:

    fused(item) = 1 / (60 + rank_embedding(item)) + 1 / (60 + rank_lexical(item))

This needs no calibration between the two scales. The concept still being typed, before its comma, is scored on every keystroke, lexically and by meaning (decision 28). The lexical score is the typeahead the list gives up (decision 16).

Half a word embeds as noise: under bge, "doct" sits nearest "CS201 coursework" and "do" nearest "buy milk", at similarities (after the baseline) of 0.1 to 0.27, while whole words' true matches sit at 0.22 to 0.47 ("doctor" and "dentist appointment", "travel" and "book flights"). Two rules keep that noise from steering the list:

- A query concept that is the start of one of an item concept's words scores 1 by meaning too, so meaning never outvotes typeahead.
- A similarity under 0.15 counts as 0, so noise does not reorder items the concept does not touch; they stay in agenda order.

`EmbeddingServiceTests.FragmentsTable` prints the table these numbers come from.

### 4.5 Metadata in a query

A date concept in the query ("tomorrow", "this week", "overdue") filters to items in that range. A priority concept filters to that priority. Filters combine with the content concepts: "tomorrow, physics" is physics items due tomorrow, ranked by salience. With only metadata concepts, the filtered items are in agenda order.

### 4.6 The result cap

The cap (default 200) applies after ranking. The scan still covers every concept, since the scan is what is cheap; only the list is cut.

## 5. The embedding service

A shell-owned service in Core, reached through `ProgramServices`, built on the same rules as `AudioService` (`architecture.md`, section 4.7): strings go in, float arrays come out, and nothing in its interface takes a delegate. This also settles the native-library question. onnxruntime is a native DLL, and native libraries do not unload with a collectible load context; in the shell it is loaded once for the process, rather than once per generation of a program.

- **Runtime.** Microsoft.ML.OnnxRuntime, with Microsoft.ML.Tokenizers for the BERT WordPiece tokenizer. The shell's publish gains a native DLL beside SRUI's four.
- **Models.** Candidates are all-MiniLM-L6-v2 (384 dimensions, about 22M parameters, about 23 MB as int8, no query prefixes) and bge-small-en-v1.5 (the same size, better retrieval, with an instruction prefix on queries). Prefixes, if any, are the service's business, never the caller's. Not e5 (prefix rules) or nomic (about six times larger) at first.
- **Scores differ between models.** bge's cosines are bunched high: unrelated pairs often score 0.4 to 0.6, where MiniLM's sit near 0. The power mean's floor (section 4.3) assumes the latter. So each model carries a baseline b, the typical cosine of unrelated text, measured once, and the service rescales before anything else sees a score:

      s' = max(0, (cos - b) / (1 - b))

  Ranking by fused rank (section 4.4) is unaffected; the power mean is not.
- **Where models live.** A `models\` folder in the profile (`architecture.md`, section 4.13), fetched on first use rather than shipped in the shell, the way rclone is.
- **Settings.** A global "Embedding model" descriptor is the default. A system's own model overrides it.
- **Cost.** A short concept embeds in a few milliseconds on CPU, so embedding inline when a comma or Enter closes a concept is within budget. Loading a model takes much longer and happens on a worker when a system opens. Until it is loaded, ranking is lexical.
- **Storage.** int8, quantized per vector, symmetric:

      scale_v = max(|v_i|) / 127
      stored_i = round(v_i / scale_v)
      dot(q, v) ~ scale_q * scale_v * sum of q8_i * v8_i     // integer dot, widened to int32

  The query is quantized the same way, so the scan is an integer dot product (`Vector256` with widening). That is four times less memory than float32, and ranking order barely changes.

## 6. The parser

### 6.1 Splitting

Split on commas, trim the whitespace around each piece, and drop empty pieces. Each piece is a concept.

### 6.2 The safety rule

A concept becomes metadata only if the grammar consumes every one of its tokens. Otherwise the whole concept is content and is embedded. "tomorrow 2 pm" is metadata. "meeting about the friday report" is content, because "meeting" is not grammar. This rule prevents most misparses. The rest are caught by speech: an add confirms what was understood ("Added, tomorrow 2 PM, high priority"), so a misparse is heard at once, and undo takes it back.

A concept that is only a date word ("friday") is a date. To make it content, or to keep a comma inside a concept ("Smith, John"), the user types it inside double quotes. A double quote toggles raw mode, spoken as "raw on" and "raw off". Inside raw mode, commas do not split and the parser does not apply. The quotes are not stored. Single quotes are apostrophes, never raw mode.

### 6.3 Spelling tolerance

Tokens are corrected against the grammar's closed vocabulary only, never against English in general:

    for each token t:
        if t is in the vocabulary: keep it
        otherwise, candidates = vocabulary words w where
            damerau_levenshtein(t, w) <= limit(length of t)
            or phonetic_key(t) == phonetic_key(w)
        limit: 0 for length 3 or less, 1 for 4 to 6, 2 for 7 or more
        accept a candidate only if it is the only one,
            and only if the whole concept then parses

Damerau-Levenshtein counts a swap of two neighbouring letters as one edit. The length limit keeps "mon" from becoming "man", and "sun" from becoming "sat". Accepting a correction only when the whole concept parses means a correction cannot turn an ordinary phrase into a date. Edit distance catches "tomorow" and "priorety". The phonetic key (a Metaphone variant, compared exactly) catches the errors of someone spelling by ear, such as "wensday", "febuary", "thirsday". Learners also produce constructed words that are neither: "yestoday". The vocabulary can carry such forms as known aliases.

The tuning set is a test table of real misspellings, collected over time, each with the word it should become or "content". It plays the part `FindTheRulesTests`' entropy table plays for Puzzle Set.

### 6.4 What it understands in the first version

- **Dates:** today, tomorrow, yesterday, weekday names, "this" or "next" and a weekday, month and day in either order, "in 3 days" (also weeks, months).
- **Times:** "2 pm", "14:00", noon, midnight, morning, afternoon, evening, tonight; "all day".
- **Recurrence:** "every" and a weekday, day, week, month, or year; "every other week"; "every 3 days"; "weekdays"; "until december"; "for 5 times".
- **Durations:** "for 2 hours", "for 30 minutes".
- **Reminders:** "remind me 10 minutes before", "remind me at 9"; after the item falls overdue, "overdue", "overdue 2 hours", "remind me 2 hours after", "overdue every day" (section 7.1). Any number, before and after together.
- **Priority:** low, medium, and high: "high priority", "high", "p1"; "medium priority", "p2"; "low priority", "p3"; "urgent" as high.
- **Filters, in a query only:** overdue, "this week", "next week", archived.
- **An amount alone** is from now: "2 hours" is "in 2 hours", "3 days" is "in 3 days"; "for 2 hours" stays a duration.

## 7. The calendar model

1. **Recurrence** is a subset of RFC 5545's RRULE: frequency, interval, by-day, by-month-day, and until or count. "every friday" is `FREQ=WEEKLY;BYDAY=FR`, "every other week" is `INTERVAL=2`, "weekdays" is `BYDAY=MO,TU,WE,TH,FR`. iCalendar import and export comes almost free later; Ical.Net exists if full support is ever wanted.
2. **Local wall time and a time-zone id, never UTC**, for anything recurring. "every friday 9am" must stay at 9 across a clock change. This is the classic calendar bug. The id is Windows' own, through `TimeZoneInfo`.
3. **All-day is a date**, its own type, not a time at midnight.
4. **A time with no date** ("2 pm") is today if it is still ahead, otherwise tomorrow.
5. **Relative dates.** "friday" and "this friday" are the coming Friday, which on a Friday is today: 0 to 6 days ahead. "next friday" is the Friday after that, always 7 to 13 days ahead. The British ambiguity is settled one way and never varies, so it can become a habit. "until december" means until 1 December, exclusive: a recurrence ends before December starts. The item's line reads dates by the same rules (section 3.1).
6. **Completing a recurring item** advances it to its next occurrence after today, not after its old date, so a week of missed dailies does not leave a backlog.

### 7.1 Reminders

Reminders fire from a program-level tick (`Capability.Ticks`, `architecture.md`, section 4.7), as the shell's notifications (`architecture.md`, section 7). A tick runs whether or not an organizer instance is open, but cannot afford to open every system each time. So the program's settings document keeps a small index of each system's next reminder, updated whenever a system writes. The tick reads only that index. A reminder that fell due while Lightspeed was closed is sent at the next start.

A reminder's title is the item's content, its text the item's recurrence and priority (`Reading.Extras`), and its time the item's own, so the shell says how far off the item is whenever it is read, which is all of the date and time it needs: "Organizer, in 10 minutes, physics lecture", "Organizer, in 5 minutes, standup, every weekday", and a missed one "Organizer, 2 pm, physics lecture". An all-day item's is date-only. Its id, which is also the argument handed back on opening, is the item's id and its system's path. After every write to an open system the reminders in the list are kept in step (`Reminders.Sync`): an edit updates its reminder without telling it again, and an item completed, deleted, or left without a date takes its reminder away. Opening one goes to the instance holding its system (`NotificationClaim`), or starts one on that system, and opens the item's view.

### 7.2 Overdue reminders, defaults, and the daily summary

An overdue reminder counts from when the item falls overdue: a timed item at its time (its start, even with a duration), an all-day item at 9 am the next day, the base its other reminders use. "overdue every day" repeats until the item is completed or moved, stepping in wall time; repeats missed while Lightspeed was closed are sent once. On a recurring item it counts from the current occurrence, so "every monday, overdue every day" nags Tuesday to Sunday and starts again from the next Monday once done.

A reminder must have something to count from. One at a moment of its own on an item with no when ("remind me in 10 minutes", "remind me tomorrow at 9") gives the item that moment, with a reminder at the time. One that counts from the item's time ("remind me", "10 minutes before", "overdue 2 hours") on an undated item is refused, in the Add box with the line kept to be finished, and in the When box: "A reminder needs a date or time".

A system may set a default reminder ("30 minutes before") and a default overdue reminder ("every day"), in its settings dialog. The first joins an item when it gains a time and has no reminder before it of its own; the second when it gains a date and has no overdue reminder of its own. Only on gaining: a default taken off an item is not put back by the next edit.

The daily summary, at 9 am unless the system says another time or none, is a notification of what is due today and overdue: "3 items today and 1 overdue", its text the items, overdue first, separated by semicolons. A day with nothing sends nothing. One missed while closed is sent at the next start, unless that start is before the day's own summary time. Opening it shows the system's agenda. It rides the reminders' index (section 7.1): a system's next moment is the earlier of its next reminder and its next summary.

## 8. Testing

`IEmbedder` has a deterministic fake for the suite: a hashed bag of trigrams is enough to test ranking logic, decay, the cap, and the filters. One test against the real model returns early when the model is absent. The parser is tested on its own against the misspelling table and a table of phrases with the metadata each should give, with "now" fixed by the test. The agenda order and the reminder tick are tested with a fake clock.

## 9. As built

Built: the parser, systems, the sort list, the Add box, the item view, the system settings, the archive, reminders, and the shell's embedding service with bge-small and MiniLM. Where the build settled something the notes left loose, or departed from them:

1. **Fading applies when the user types, or when focus arrives; not on arrows.** Decision 5 said "the user's next input". Re-ranking on an arrow press would move the list under the very key meant to walk it.
2. **"no filter" is never said.** Arriving with no concepts reads "Items list" and the item; concepts are read ("filter milk, phys") only when there are some.
3. **A new top item is read with its position** ("buy milk 1 of 2"), as everywhere in SRUI: the cursor landing on an item reads where it landed.
4. **A line with no content adds nothing**, and says so: "Nothing to add, only a date or priority".
5. **A recurring item reads its next date only when its rule alone would give another.** "every weekday 9 am" needs nothing more; a series on the 15th says "every month nov 15"; a daily one completed for today says "every day tomorrow".
6. **"until friday" includes the Friday;** "until december" stops before 1 December, as decided.
7. **A time with "at" and no am or pm** is the afternoon for 1 to 7 and the morning from 8: "at 5" is 5 pm, "at 9" is 9 am. "tonight" is 8 pm unless a time is given. A date with no year that has passed is next year's, except in a query.
8. **An abbreviation alone is content:** "sun", "wed", "may" alone are words, not dates. With something else ("sun 2 pm") they are grammar. A misspelling is corrected by edit distance only to a word with the same first letter; the phonetic key catches the rest ("chewsday").
9. **The model comes from Hugging Face,** pinned to a commit with each file's size and SHA-256: Xenova's int8 exports, 34 MB for bge-small and 23 MB for MiniLM. rmichie.com may host them once the suite is more public. Measured on the workstation: bge-small takes 1.6 ms an embedding and MiniLM 0.8; unrelated short texts average a cosine of 0.53 under bge and 0.14 under MiniLM, which are the baselines.
10. **The embedding service is its own library** (`repos/lscs/Embeddings`), carried by the executable like Home and Settings, so no program package carries ONNX Runtime; Core holds only the interface.
11. **Keys:** Ctrl+D completes, or restores in the archive; Delete deletes after asking; Ctrl+A switches between the archive and active items; Ctrl+V attaches the files on Lightspeed's file clipboard (not yet the Windows one) to the item under the cursor, or in the item view's file list; F1 in the list says all of it.
12. **Reminders for an all-day item count from 9 am.** A reminder already past when its item is added or rescheduled is not fired.
13. **The item view is four parts:** the item's text (comma-separated concepts, never parsed), its notes, a When box in the Add box's words (date, time, recurrence, duration, reminders), parsed back on close and refused if any of it is not one of those, and a Priority list. Switching systems says nothing of its own.
14. **The scan is a few milliseconds; the work around it was not.** Measured 26 October 2026 at 100,000 items (180,000 concepts) on the workstation: a keystroke took 156 ms, 343 with two concepts committed, while the dot products themselves were the predicted few milliseconds. Allocation and pointer-chasing in the letter scoring, a full sort of every candidate, and rescoring committed concepts on every keystroke were the rest. Now about 7 ms, bge's 1.5 ms of inference included; 3 ms at 10,000 items, 16 at 300,000. Re-ranking after a change (Ctrl+D, an add) is about 1.5 ms. Results are unchanged, place for place, held to a reference implementation by `OrganizerRankerTests`. How: each concept's scores are kept while it is committed, so a keystroke scores only the concept being typed; items no concept touches share the bottom rank in both rankings and fall to the agenda, so only touched items are ranked and only the shown few sorted; the scan reads concepts and vectors laid end to end, on every core; and the store keeps a short log of changes that the ranker follows rather than starting again. At 100,000 the scan reads about 65 MB a keystroke and is bounded by memory bandwidth, so the next factor needs fewer bytes, which means approximating (see section 4.1 on when an index earns its place). `OrganizerScaleTests` is the benchmark: `ORGANIZER_BENCH` set to a size, run in Release.
15. **Overdue in the line.** An overdue item's line ends "overdue" ("physics, yesterday, overdue"): by its time for a timed item, by its day for an all-day one. The "overdue" filter still goes by day, since the ranker's candidates are cached by day.
16. **Rescheduling** is Ctrl+R: the item view, on the When box with its date, time, and recurrence selected, so typing "friday 3 pm" and Enter moves the item and keeps its duration and reminders. Enter outside the notes and the files closes the item view, as Escape does.
