/* rgschan.c: Sound channel objects
        for RemGlk, remote-procedure-call implementation of the Glk API.
    Designed by Andrew Plotkin <erkyrath@eblong.com>
    http://eblong.com/zarf/glk/
*/

#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "glk.h"
#include "remglk.h"
#include "rgdata.h"
#include "gi_blorb.h"

/* Lightspeed: upstream has no sound at all. Here the display does the
   playing, and is told in each update what the channels have been told
   since the last, in order:

     "schannels": [ { "id":1, "op":"play", "snd":3, "repeats":1, "notify":0 },
       { "id":1, "op":"volume", "vol":65536, "dur":0, "notify":0 },
       { "id":1, "op":"stop" }, "pause", "unpause", "destroy" ]

   A repeats of -1 is for ever. The display reads the sounds out of the
   blorb itself. When one that asked to notify ends, or a volume change
   does, it says so with an input:

     { "type":"sound", "gen":5, "snd":3, "notify":1 }
     { "type":"volume", "gen":5, "notify":1 }

   An interpreter with sounds of another kind, which is TADS, has
   remglk_sound_tag(), whose JSON objects go out as "soundtags". */

static gen_list_t channel_ops = { NULL, 0, 0 }; /* char*, each some JSON */
static gen_list_t sound_tags = { NULL, 0, 0 }; /* the same */

static void add_json(gen_list_t *list, const char *json)
{
    size_t len = strlen(json) + 1;
    char *copy = (char *)malloc(len);
    if (!copy)
        return;
    memcpy(copy, json, len);
    gen_list_append(list, copy);
}

static void print_json_list(gen_list_t *list, const char *name, FILE *fl)
{
    int ix;
    if (!list->count)
        return;
    fprintf(fl, ",\n \"%s\":[\n", name);
    for (ix=0; ix<list->count; ix++) {
        fprintf(fl, "%s%s\n", (char *)list->list[ix], (ix+1 < list->count) ? "," : "");
        free(list->list[ix]);
    }
    fprintf(fl, " ]");
    gen_list_free(list);
}

/* Write what there is to say about sound into an update, and forget it. */
void gli_sounds_print(FILE *fl)
{
    print_json_list(&channel_ops, "schannels", fl);
    print_json_list(&sound_tags, "soundtags", fl);
}

void remglk_sound_tag(const char *json)
{
    if (gli_supportcaps.sound)
        add_json(&sound_tags, json);
}

#ifdef GLK_MODULE_SOUND

#define MAGIC_SCHANNEL_NUM (9828)

struct glk_schannel_struct {
    glui32 magicnum;
    glui32 rock;
    glui32 updatetag;
    gidispatch_rock_t disprock;
    struct glk_schannel_struct *next, *prev;
};

static schanid_t channel_list = NULL;
static glui32 last_tag = 0;

#define VALID(chan) ((chan) && (chan)->magicnum == MAGIC_SCHANNEL_NUM)

static void add_op(schanid_t chan, const char *op)
{
    char buf[128];
    sprintf(buf, "{ \"id\":%lu, \"op\":\"%s\" }", (unsigned long)chan->updatetag, op);
    add_json(&channel_ops, buf);
}

/* Whether there is a sound of a kind that the display can play. */
static int can_play(glui32 snd)
{
    giblorb_result_t res;
    giblorb_map_t *map = giblorb_get_resource_map();
    if (!map || giblorb_load_resource(map, giblorb_method_DontLoad, &res, giblorb_ID_Snd, snd))
        return FALSE;
    return res.chunktype == giblorb_make_id('F', 'O', 'R', 'M') /* AIFF */
        || res.chunktype == giblorb_make_id('A', 'I', 'F', 'F')
        || res.chunktype == giblorb_make_id('O', 'G', 'G', 'V')
        || res.chunktype == giblorb_make_id('M', 'P', '3', ' ')
        || res.chunktype == giblorb_make_id('W', 'A', 'V', ' ');
}

gidispatch_rock_t gli_schannel_get_disprock(schanid_t chan)
{
    return chan->disprock;
}

void gli_schannel_set_disprock(schanid_t chan, gidispatch_rock_t rock)
{
    chan->disprock = rock;
}

schanid_t glk_schannel_create(glui32 rock)
{
    return glk_schannel_create_ext(rock, 0x10000);
}

void glk_schannel_destroy(schanid_t chan)
{
    if (!VALID(chan)) {
        gli_strict_warning("schannel_destroy: invalid id.");
        return;
    }

    add_op(chan, "destroy");
    if (gli_unregister_obj)
        (*gli_unregister_obj)(chan, gidisp_Class_Schannel, chan->disprock);

    if (chan->prev)
        chan->prev->next = chan->next;
    else
        channel_list = chan->next;
    if (chan->next)
        chan->next->prev = chan->prev;
    chan->magicnum = 0;
    free(chan);
}

schanid_t glk_schannel_iterate(schanid_t chan, glui32 *rockptr)
{
    chan = chan ? chan->next : channel_list;
    if (rockptr)
        *rockptr = chan ? chan->rock : 0;
    return chan;
}

glui32 glk_schannel_get_rock(schanid_t chan)
{
    if (!VALID(chan)) {
        gli_strict_warning("schannel_get_rock: invalid id.");
        return 0;
    }
    return chan->rock;
}

glui32 glk_schannel_play(schanid_t chan, glui32 snd)
{
    return glk_schannel_play_ext(chan, snd, 1, 0);
}

glui32 glk_schannel_play_ext(schanid_t chan, glui32 snd, glui32 repeats,
    glui32 notify)
{
    char buf[192];

    if (!VALID(chan)) {
        gli_strict_warning("schannel_play_ext: invalid id.");
        return 0;
    }

    /* What was playing stops, whether or not this does. */
    if (repeats == 0 || !can_play(snd)) {
        add_op(chan, "stop");
        return repeats == 0;
    }

    sprintf(buf, "{ \"id\":%lu, \"op\":\"play\", \"snd\":%lu, \"repeats\":%ld, \"notify\":%lu }",
        (unsigned long)chan->updatetag, (unsigned long)snd,
        (repeats == 0xFFFFFFFF) ? -1L : (long)(repeats & 0x7FFFFFFF), (unsigned long)notify);
    add_json(&channel_ops, buf);
    return 1;
}

void glk_schannel_stop(schanid_t chan)
{
    if (!VALID(chan)) {
        gli_strict_warning("schannel_stop: invalid id.");
        return;
    }
    add_op(chan, "stop");
}

void glk_schannel_set_volume(schanid_t chan, glui32 vol)
{
    glk_schannel_set_volume_ext(chan, vol, 0, 0);
}

void glk_sound_load_hint(glui32 snd, glui32 flag)
{
    /* The display loads a sound when it is played. */
}

#ifdef GLK_MODULE_SOUND2

schanid_t glk_schannel_create_ext(glui32 rock, glui32 volume)
{
    schanid_t chan;

    if (!gli_supportcaps.sound)
        return NULL;
    chan = (schanid_t)malloc(sizeof(struct glk_schannel_struct));
    if (!chan)
        return NULL;

    chan->magicnum = MAGIC_SCHANNEL_NUM;
    chan->rock = rock;
    chan->updatetag = ++last_tag;
    chan->prev = NULL;
    chan->next = channel_list;
    channel_list = chan;
    if (chan->next)
        chan->next->prev = chan;

    if (gli_register_obj)
        chan->disprock = (*gli_register_obj)(chan, gidisp_Class_Schannel);
    else
        chan->disprock.ptr = NULL;

    if (volume != 0x10000)
        glk_schannel_set_volume_ext(chan, volume, 0, 0);
    return chan;
}

glui32 glk_schannel_play_multi(schanid_t *chanarray, glui32 chancount,
    glui32 *sndarray, glui32 soundcount, glui32 notify)
{
    glui32 ix, count = 0;

    if (chancount != soundcount) {
        gli_strict_warning("schannel_play_multi: channel count does not match sound count.");
        return 0;
    }
    for (ix=0; ix<chancount; ix++)
        count += glk_schannel_play_ext(chanarray[ix], sndarray[ix], 1, notify);
    return count;
}

void glk_schannel_pause(schanid_t chan)
{
    if (!VALID(chan)) {
        gli_strict_warning("schannel_pause: invalid id.");
        return;
    }
    add_op(chan, "pause");
}

void glk_schannel_unpause(schanid_t chan)
{
    if (!VALID(chan)) {
        gli_strict_warning("schannel_unpause: invalid id.");
        return;
    }
    add_op(chan, "unpause");
}

void glk_schannel_set_volume_ext(schanid_t chan, glui32 vol,
    glui32 duration, glui32 notify)
{
    char buf[192];

    if (!VALID(chan)) {
        gli_strict_warning("schannel_set_volume_ext: invalid id.");
        return;
    }
    sprintf(buf, "{ \"id\":%lu, \"op\":\"volume\", \"vol\":%lu, \"dur\":%lu, \"notify\":%lu }",
        (unsigned long)chan->updatetag, (unsigned long)vol, (unsigned long)duration, (unsigned long)notify);
    add_json(&channel_ops, buf);
}

#endif /* GLK_MODULE_SOUND2 */

#endif /* GLK_MODULE_SOUND */
