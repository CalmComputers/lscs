/* rgdebug.h: Lightspeed's. Questions from the display's debug tools, which
   are not inputs: they have an ID and no generation, and are answered
   wherever the library is waiting. PATCHES.md has the messages. */

#ifndef RGDEBUG_H
#define RGDEBUG_H

/* Answer a question. What comes back is malloced UTF-8: the members of the
   answer's JSON object, without its braces, its type, or its ID. It must
   neither call Glk nor throw. */
typedef char *(*rgdebug_handler_t)(void *question);

/* Until there is a handler, the display is not told that it can ask. */
extern void rgdebug_set_handler(rgdebug_handler_t handler);

/* A member that is a string, or item ix of one that is a list of strings,
   as malloced UTF-8. NULL when there is none. */
extern char *rgdebug_string(void *question, const char *name);
extern char *rgdebug_item(void *question, const char *name, int ix);

/* A member that is a number. False when there is none. */
extern int rgdebug_number(void *question, const char *name, long *value);

#endif /* RGDEBUG_H */
