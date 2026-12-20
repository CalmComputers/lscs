/* The POSIX calls src/osportable.cc makes that the Windows C runtime
 * has not got. Forced into every file by build-t3make.ps1. */
#ifndef LIGHTSPEED_POSIX_H
#define LIGHTSPEED_POSIX_H
#include <stdlib.h>
#include <string.h>
#include <direct.h>
#include <io.h>
#include <limits.h>
#include <unistd.h>
#include <sys/types.h>
#include <sys/stat.h>

#ifndef S_IFLNK
#define S_IFLNK 0120000
#endif
#ifndef NGROUPS_MAX
#define NGROUPS_MAX 16
#endif
#ifdef __cplusplus
typedef int gid_t;
static inline int mkdir(const char *path, int) { return _mkdir(path); }
#endif
#define lstat stat
/* One user, who owns every file: st_uid is always 0 here. */
static inline int geteuid(void) { return 0; }
static inline int getegid(void) { return 0; }
static inline int getgroups(int n, int *list) { (void)n; (void)list; return 0; }
static inline int readlink(const char *p, char *b, size_t n) { (void)p; (void)b; (void)n; return -1; }
/* Null for a path that is not there, as realpath is. */
static inline char *realpath(const char *path, char *to)
{ return _access(path, 0) == 0 ? _fullpath(to, path, 4096) : 0; }
#endif
