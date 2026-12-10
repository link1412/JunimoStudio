#include "system.h"

#import <AppKit/AppKit.h>

#include <cerrno>
#include <csignal>
#include <pthread.h>
#include <unistd.h>

#include "pluginterfaces/gui/iplugview.h"

@interface JunimoWindowDelegate : NSObject <NSWindowDelegate>
@property(nonatomic, copy) void (^closing)(void);
@end
@implementation JunimoWindowDelegate
- (void)windowWillClose:(NSNotification*)notification {
    if (self.closing) self.closing();
}
@end

namespace junimo::os {
namespace {

int answers = -1;

class MacWindow : public Window {
public:
    MacWindow(const std::string& title, int width, int height, std::function<void()> closed) {
        window = [[NSWindow alloc]
            initWithContentRect:NSMakeRect(0, 0, width, height)
                      styleMask:NSWindowStyleMaskTitled | NSWindowStyleMaskClosable | NSWindowStyleMaskMiniaturizable
                        backing:NSBackingStoreBuffered
                          defer:NO];
        window.releasedWhenClosed = NO;
        window.title = [NSString stringWithUTF8String:title.c_str()];
        window.level = NSFloatingWindowLevel;       // over the game, fullscreen too
        window.collectionBehavior = NSWindowCollectionBehaviorCanJoinAllSpaces | NSWindowCollectionBehaviorFullScreenAuxiliary;
        delegate = [[JunimoWindowDelegate alloc] init];
        delegate.closing = ^{ closed(); };
        window.delegate = delegate;
        [NSApp setActivationPolicy:NSApplicationActivationPolicyAccessory];
    }

    ~MacWindow() override {
        window.delegate = nil;
        [window orderOut:nil];
        [NSApp setActivationPolicy:NSApplicationActivationPolicyProhibited];
    }

    void* view() override { return (__bridge void*)window.contentView; }

    void resize(int width, int height) override {
        NSRect frame = [window frameRectForContentRect:NSMakeRect(0, 0, width, height)];
        frame.origin = NSMakePoint(window.frame.origin.x, NSMaxY(window.frame) - frame.size.height);   // the top stays put
        [window setFrame:frame display:YES];
    }

    void show() override {
        if (!shown) [window center];
        shown = true;
        [window makeKeyAndOrderFront:nil];
        [NSApp activateIgnoringOtherApps:YES];
    }

private:
    NSWindow* window;
    JunimoWindowDelegate* delegate;
    bool shown = false;
};

}  // namespace

bool takePipes() {
    answers = dup(STDOUT_FILENO);
    dup2(STDERR_FILENO, STDOUT_FILENO);
    signal(SIGPIPE, SIG_IGN);
    return answers >= 0;
}

bool read(void* to, size_t bytes) {
    for (auto* p = static_cast<char*>(to); bytes;) {
        ssize_t done = ::read(STDIN_FILENO, p, bytes);
        if (done <= 0) { if (done < 0 && errno == EINTR) continue; return false; }
        p += done;
        bytes -= size_t(done);
    }
    return true;
}

bool write(const void* from, size_t bytes) {
    for (auto* p = static_cast<const char*>(from); bytes;) {
        ssize_t done = ::write(answers, p, bytes);
        if (done <= 0) { if (done < 0 && errno == EINTR) continue; return false; }
        p += done;
        bytes -= size_t(done);
    }
    return true;
}

void run(const std::function<void()>& started) {
    @autoreleasepool {
        NSApplication* app = [NSApplication sharedApplication];
        [app setActivationPolicy:NSApplicationActivationPolicyProhibited];
        id activity = [[NSProcessInfo processInfo]
            beginActivityWithOptions:NSActivityUserInitiated | NSActivityLatencyCritical
                              reason:@"audio"];                       // no App Nap
        started();
        [app run];
        (void)activity;
    }
}

void later(std::function<void()> task) {
    dispatch_async(dispatch_get_main_queue(), ^{ task(); });
}

void turn(double seconds) { CFRunLoopRunInMode(kCFRunLoopDefaultMode, seconds, false); }

void leave() { _exit(0); }

void raise() { pthread_set_qos_class_self_np(QOS_CLASS_USER_INTERACTIVE, 0); }

bool open(std::string&, std::string&) { return true; }

const char* const Window::Kind = Steinberg::kPlatformTypeNSView;

std::unique_ptr<Window> Window::create(const std::string& title, int width, int height, std::function<void()> closed) {
    return std::make_unique<MacWindow>(title, width, height, std::move(closed));
}

}  // namespace junimo::os
