/* startup.c: ours, in place of Git's git_unix.c. It opens the story for
   RemGlk, gives Git far larger buffers than its own startup does, and
   shows a fatal error in the story's window, after the text of the turn
   it happened in, where upstream's loses that text. */

#include "git.h"
#include <glkstart.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

/* Both in megabytes. PATCHES.md has how these were chosen. */
#define CACHE_DEFAULT 16
#define UNDO_DEFAULT 128
#define SIZE_LIMIT 1024

glkunix_argumentlist_t glkunix_arguments[] =
{
    { "--cache", glkunix_arg_ValueFollows, "Megabytes for translated code (default 16)." },
    { "--undo", glkunix_arg_ValueFollows, "Megabytes for undo (default 128)." },
    { "", glkunix_arg_ValueFollows, "filename: The game file to load." },
    { NULL, glkunix_arg_End, NULL }
};

static strid_t sStory = NULL;
static git_uint32 sCache = CACHE_DEFAULT, sUndo = UNDO_DEFAULT;
static const char * sProblem = NULL;

static git_uint32 megabytes (const char * text)
{
    char * end;
    long value = strtol (text, &end, 10);
    if (end == text || *end || value < 1 || value > SIZE_LIMIT)
    {
        sProblem = "--cache and --undo take a number of megabytes, from 1 to 1024";
        return 1;
    }
    return (git_uint32) value;
}

int glkunix_startup_code (glkunix_startup_t * data)
{
    const char * filename = NULL;
    int i;

    /* RemGlk has checked that each option has its value. */
    for (i = 1 ; i < data->argc ; ++i)
    {
        if (strcmp (data->argv [i], "--cache") == 0)
            sCache = megabytes (data->argv [++i]);
        else if (strcmp (data->argv [i], "--undo") == 0)
            sUndo = megabytes (data->argv [++i]);
        else
            filename = data->argv [i];
    }

    if (filename == NULL)
        sProblem = "No game file was named";
    else
    {
        glkunix_set_base_file ((char *) filename);
        sStory = glkunix_stream_open_pathname ((char *) filename, 0, 0);
        if (sStory == NULL)
            sProblem = "The game file could not be opened";
    }

    /* A problem is told from glk_main, when there is a display. */
    return 1;
}

void glk_main ()
{
    if (sProblem)
        fatalError (sProblem);
    initInspect ();
    gitWithStream (sStory, sCache * 1024 * 1024, sUndo * 1024 * 1024);
}

void fatalError (const char * s)
{
    winid_t window = NULL;
    glui32 rock;

    while ((window = glk_window_iterate (window, &rock)) != NULL)
        if (glk_window_get_type (window) == wintype_TextBuffer)
            break;

    if (window == NULL)
    {
        /* Nowhere to show it: the display reads this instead. */
        fprintf (stderr, "%s\n", s);
        exit (1);
    }

    glk_set_window (window);
    glk_put_string ("\nGit fatal error: ");
    glk_put_string ((char *) s);
    glk_put_string ("\n");
    glk_exit ();
    exit (1);
}

void fatalErrorI (const char * s, int i)
{
    char message [256];
    snprintf (message, sizeof message, "%s (%X)", s, i);
    fatalError (message);
}
