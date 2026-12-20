/* What tads3/osifcnet.h needs of a system where TADS's networking is
 * not built: a counter, and locks and events that do nothing, since
 * the compiler has one thread. */
#ifndef OSNETWIN_H
#define OSNETWIN_H
class OS_Counter
{
public:
    OS_Counter(long c = 1) : c(c) { }
    long get() const { return c; }
    long inc() { return ++c; }
    long dec() { return --c; }
private:
    long c;
};
#include "vmrefcnt.h"
class OS_Mutex: public CVmRefCntObj
{
public:
    void lock() { }
    int test_lock() { return 1; }
    void unlock() { }
};
class OS_Event: public CVmRefCntObj
{
public:
    OS_Event(int) { }
    void signal() { }
    void reset() { }
    int test() { return 0; }
};
#endif
