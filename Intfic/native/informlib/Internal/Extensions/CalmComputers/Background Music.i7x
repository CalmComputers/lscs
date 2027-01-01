Version 1 of Background Music (for Glulx only) by CalmComputers begins here.

"Loops a track of music underneath the game's sound effects, and keeps the right one playing through undo, restore, and restart."

Chapter 1 - What should be playing

[Undo and restore put these back with the rest of the game, but not what is really playing: that is compared with them afterwards.]
[The music is the number of its sound, or 0 for none. Inform has no sound name that means none.]
The current music number is a number that varies. The current music number is 0.
The current music volume is a number that varies. The current music volume is 100.
The music pausing is a truth state that varies. The music pausing is false.

This is the put the music right rule:
	bring the music up to date.

The put the music right rule is listed last in the glk object updating rules.

Chapter 2 - Phrases

To loop (SFX - sound name) as music:
	if SFX is not the current music, now the music pausing is false;
	now the current music number is the Glulx resource ID of SFX;
	bring the music up to date.

To decide whether (SFX - sound name) is the current music:
	decide on whether or not the current music number is the Glulx resource ID of SFX.

To decide whether (SFX - sound name) is not the current music:
	decide on whether or not the current music number is not the Glulx resource ID of SFX.

To stop the music:
	now the current music number is 0;
	now the music pausing is false;
	bring the music up to date.

To pause the music:
	now the music pausing is true;
	bring the music up to date.

To resume the music:
	now the music pausing is false;
	bring the music up to date.

To set the music volume to (N - number) percent:
	fade the music to N percent over 0 milliseconds.

To fade the music to (N - number) percent over (T - number) millisecond/milliseconds:
	if N is less than 0, now N is 0;
	if N is greater than 100, now N is 100;
	now the current music volume is N;
	bring the music up to date over T.

To fade the music to (N - number) percent over (T - number) second/seconds:
	fade the music to N percent over T * 1000 milliseconds.

To stop the sound effects:
	(- if (gg_foregroundchan) glk_schannel_stop(gg_foregroundchan); -).

Chapter 3 - The sound channel - unindexed

To bring the music up to date:
	bring the music up to date over 0.

To bring the music up to date over (T - number):
	have Glk play music current music number at current music volume percent with pausing music pausing over T.

To have Glk play music (ID - number) at (V - number) percent with pausing (P - truth state) over (T - number):
	(- BackgroundMusic({ID}, {V}, {P}, {T}); -).

Include (-
Constant BACKGROUND_MUSIC_ROCK = $4D550000;

! The music has a channel of its own, since Inform silences its two after an
! undo. The channel's rock says which sound it was made for. Glk keeps that,
! and undo doesn't touch it, so it is how to tell what is really playing.
[ BackgroundMusic id volume paused time   channel next found;
	if (glk_gestalt(gestalt_Sound, 0) == 0) return;
	channel = glk_schannel_iterate(0, 0);
	while (channel) {
		next = glk_schannel_iterate(channel, 0);
		if ((glk_schannel_get_rock(channel) & $FFFF0000) == BACKGROUND_MUSIC_ROCK) {
			if (id && found == 0 && glk_schannel_get_rock(channel) == BACKGROUND_MUSIC_ROCK + id) found = channel;
			else glk_schannel_destroy(channel);
		}
		channel = next;
	}
	if (id == 0) return;
	volume = volume * 65536 / 100;
	if (found) BackgroundMusicState(found, volume, paused, time);
	else {
		found = glk_schannel_create(BACKGROUND_MUSIC_ROCK + id);
		if (found == 0) return;
		BackgroundMusicState(found, volume, paused, 0);
		glk_schannel_play_ext(found, id, -1, 0);
	}
];

! Pausing and fading came later than the rest of Glk's sound.
[ BackgroundMusicState channel volume paused time;
	if (glk_gestalt(gestalt_Sound2, 0) == 0) {
		if (paused) volume = 0;
		glk_schannel_set_volume(channel, volume);
		return;
	}
	glk_schannel_set_volume_ext(channel, volume, time, 0);
	if (paused) glk_schannel_pause(channel);
	else glk_schannel_unpause(channel);
];
-).

Background Music ends here.

---- DOCUMENTATION ----

Chapter: Playing music

Inform's own phrase, "play the sound of...", plays a sound once, and each sound cuts off the one before. This extension adds a track that loops underneath. The files go in the Sounds folder of the project's materials, and are best as Ogg Vorbis.

	Include Background Music by CalmComputers.

	Sound of cave theme is the file "cave.ogg".

	When play begins:
		loop the sound of cave theme as music.

Looping the track that is already playing leaves it alone, so a rule can ask for a room's music each time the player walks in. Looping another one replaces it.

	stop the music
	pause the music
	resume the music

A rule can ask which track it is:

	if the sound of cave theme is the current music, say "It is that tune again."

Section: Volume

	set the music volume to 50 percent
	fade the music to 0 percent over 3 seconds
	fade the music to 100 percent over 500 milliseconds

The volume belongs to the music and not to the track, so the next track starts at the same one. After fading to 0, set it back before looping something else.

Section: Sound effects

Inform's own phrase still plays these. One that is long can be cut short:

	stop the sound effects

Section: Undo, restore, and restart

The music is put back to what it was at that point in the game. If the same track is already playing, it carries on without starting again.

Example: * The Bell - Music that changes from room to room, and makes way for a bell.

	*: "The Bell"

	Include Background Music by CalmComputers.

	Sound of tower theme is the file "tower.ogg".
	Sound of garden theme is the file "garden.ogg".
	Sound of bell is the file "bell.ogg".

	The Tower is a room. The brass bell is in the Tower. The Garden is outside from the Tower.

	A room has a sound name called the theme. The theme of the Tower is the sound of tower theme. The theme of the Garden is the sound of garden theme.

	Carry out looking:
		loop the theme of the location as music.

	Instead of pushing the brass bell:
		set the music volume to 20 percent;
		play the sound of bell;
		fade the music to 100 percent over 4 seconds;
		say "It rings, and rings."

	Test me with "push bell / out / in".
