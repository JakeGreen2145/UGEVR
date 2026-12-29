// The production write(2) sends native input_event records through stdout.
// No kernel device is opened or created. Reject unexpected capabilities.
#include <linux/uinput.h>
#include <fcntl.h>
#include <unistd.h>
#include <cassert>
#include <cstdarg>
#include <cstring>
#include <set>

extern "C" int __wrap_open(const char* path, int flags, ...) {
    assert(!std::strcmp(path,"/dev/uinput") && (flags & O_ACCMODE) == O_WRONLY);
    return dup(STDOUT_FILENO);
}
extern "C" int __wrap_open64(const char* path, int flags, ...) { return __wrap_open(path, flags); }
extern "C" int __wrap_usleep(useconds_t) {
    // A reserved record separates polling iterations, including silent ones.
    // This distinguishes a prompt release from a stale hold until teardown.
    input_event boundary{};
    boundary.type = 0xffff;
    assert(write(STDOUT_FILENO,&boundary,sizeof(boundary)) == sizeof(boundary));
    return 0;
}
extern "C" int __wrap_ioctl(int, unsigned long op, ...) {
    static std::set<int> keys, types, axes, configured;
    static bool identity, created;
    va_list args;
    va_start(args,op);
    switch (op) {
    case UI_SET_EVBIT: types.insert(va_arg(args,int)); break;
    case UI_SET_KEYBIT: keys.insert(va_arg(args,int)); break;
    case UI_SET_ABSBIT: axes.insert(va_arg(args,int)); break;
    case UI_ABS_SETUP: {
        auto a = va_arg(args,uinput_abs_setup*);
        assert(axes.count(a->code));
        bool hat = a->code == ABS_HAT0X || a->code == ABS_HAT0Y;
        bool trigger = a->code == ABS_Z || a->code == ABS_RZ;
        assert(a->absinfo.minimum == (hat ? -1 : trigger ? 0 : -32768));
        assert(a->absinfo.maximum == (hat ? 1 : trigger ? 255 : 32767));
        configured.insert(a->code);
        break;
    }
    case UI_DEV_SETUP: {
        auto d = va_arg(args,uinput_setup*);
        assert(d->id.bustype == BUS_USB && d->id.vendor == 0x28de && d->id.product == 0x11ff);
        identity = true;
        break;
    }
    case UI_DEV_CREATE:
        assert(!created && identity);
        assert(types == std::set<int>({EV_KEY,EV_ABS}));
        assert(keys == std::set<int>({BTN_A,BTN_B,BTN_X,BTN_Y,BTN_TL,BTN_TR,BTN_START,
                                     BTN_SELECT,BTN_MODE,BTN_THUMBL,BTN_THUMBR}));
        assert(axes == std::set<int>({ABS_X,ABS_Y,ABS_RX,ABS_RY,ABS_Z,ABS_RZ,ABS_HAT0X,ABS_HAT0Y}));
        assert(axes == configured);
        created = true;
        break;
    case UI_DEV_DESTROY:
        assert(created);
        created = false;
        break;
    default: assert(false);
    }
    va_end(args);
    return 0;
}
