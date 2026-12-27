/* ossound.c -- Lightspeed: HTML TADS <SOUND> tags, for the display to play
 *
 * Each tag goes out in RemGlk's next update as a JSON object of its
 * attributes, their names in lower case.  The display finds the sound,
 * among the game's resources or beside it, and does the layers and queues.
 */

#include <stdio.h>
#include <string.h>
#include <ctype.h>

#include "glk.h"
#include "ossound.h"

/* in RemGlk's rgschan.c */
extern void remglk_sound_tag(const char *json);

static char tag[4096];
static size_t used;

static void put(char c)
{
    /* always leave room for the ending */
    if (used + 8 < sizeof(tag))
        tag[used++] = c;
}

static void put_string(const char *s, int lower)
{
    put('"');
    for ( ; *s != '\0' ; ++s)
    {
        unsigned char c = (unsigned char)*s;
        if (c < 32)
            continue;
        if (c == '"' || c == '\\')
        {
            /* never half of an escape */
            if (used + 9 >= sizeof(tag))
                break;
            put('\\');
        }
        put((char)(lower && c < 128 ? tolower(c) : c));
    }
    /* there is always room for this one */
    tag[used++] = '"';
}

void os_sound_begin(void)
{
    used = 0;
    put('{');
}

void os_sound_attr(const char *name, const char *value)
{
    /* one that would not fit is left out whole */
    if (used == 0 || used + 2 * (strlen(name) + strlen(value)) + 24 >= sizeof(tag))
        return;
    if (used > 1)
        put(',');
    put_string(name, 1);
    put(':');
    put_string(value, 0);
}

void os_sound_end(void)
{
    if (used == 0)
        return;
    tag[used++] = '}';
    tag[used] = '\0';
    used = 0;
    remglk_sound_tag(tag);
}

void os_sound_cancel(void)
{
    remglk_sound_tag("{\"cancel\":\"\"}");
}

int os_sound_supported(void)
{
    return glk_gestalt(gestalt_Sound, 0) != 0;
}
