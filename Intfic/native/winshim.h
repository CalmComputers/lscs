/* Forced into every C file of the interpreters (-include) so the Unix
   sources build with mingw unchanged: POSIX names mapped onto what the
   Windows C runtime calls them. */
#ifndef LIGHTSPEED_WINSHIM_H
#define LIGHTSPEED_WINSHIM_H
#define _POSIX_THREAD_SAFE_FUNCTIONS 1
#include <stdlib.h>
#include <string.h>
#include <time.h>
#define random rand
#define srandom srand
#define bzero(p, n) memset((p), 0, (n))
#define timegm _mkgmtime
#endif
