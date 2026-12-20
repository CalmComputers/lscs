/* The compiler's OS layer, where FrobTADS's own is Unix's. */
#include <string.h>
#include <time.h>
#include "os.h"

/* src/osportable.cc looks for "/" alone, and minds case. The compiler
 * runs a game's start-up code, which may write only to the game's own
 * folder, and by that rule nothing was in it. */
int os_is_file_in_dir(const char *filename, const char *path, int allow_subdirs, int match_self)
{
    char file[4096], folder[4096];
    size_t length;
    const char *p;
    if (_fullpath(file, filename, sizeof(file)) == 0 || _fullpath(folder, path, sizeof(folder)) == 0)
        return 0;
    length = strlen(folder);
    while (length > 0 && folder[length - 1] == '\\')
        folder[--length] = '\0';
    if (_strnicmp(file, folder, length) != 0)
        return 0;
    if (file[length] == '\0')
        return match_self;
    if (file[length] != '\\' || file[length + 1] == '\0')
        return 0;
    p = file + length + 1;
    return allow_subdirs || strchr(p, '\\') == 0;
}

/* tads2/ostzposix.c needs a struct tm that holds its offset. Only a
 * game's start-up code could ask. */
int os_get_zoneinfo_key(char *buf, size_t buflen)
{
    (void)buf; (void)buflen;
    return 0;
}

int os_get_timezone_info(struct os_tzinfo_t *info)
{
    long west = 0, bias = 0;
    int daylight = 0;
    size_t n;
    time_t now = time(0);
    const struct tm *tm = localtime(&now);
    _tzset();
    memset(info, 0, sizeof(*info));
    _get_timezone(&west);
    _get_dstbias(&bias);
    _get_daylight(&daylight);
    info->std_ofs = (int32_t)-west;
    info->dst_ofs = (int32_t)-(west + (daylight ? bias : 0));
    _get_tzname(&n, info->std_abbr, sizeof(info->std_abbr), 0);
    _get_tzname(&n, info->dst_abbr, sizeof(info->dst_abbr), 1);
    info->is_dst = tm != 0 && tm->tm_isdst > 0;
    return 1;
}
