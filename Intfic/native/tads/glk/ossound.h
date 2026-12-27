/* ossound.h -- Lightspeed: HTML TADS <SOUND> tags, for the display to play */

#ifndef OSSOUND_H
#define OSSOUND_H

#ifdef __cplusplus
extern "C" {
#endif

/* A tag as it is parsed: its beginning, each attribute, its '>'.  An
   attribute with no value has an empty one, or its own name.  Strings are
   UTF-8. */
void os_sound_begin(void);
void os_sound_attr(const char *name, const char *value);
void os_sound_end(void);

/* Clearing the screen cancels every sound. */
void os_sound_cancel(void);

/* Whether the display plays sounds. */
int os_sound_supported(void);

#ifdef __cplusplus
}
#endif

#endif
