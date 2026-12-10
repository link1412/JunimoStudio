#pragma once
// What macOS and Windows do differently (system_mac.mm, system_win.cpp): the pipes, the main thread's loop, the window a
// plug-in draws in, how a plug-in's file is opened.
#include <cstddef>
#include <functional>
#include <memory>
#include <string>

namespace junimo::os {

// The protocol's ends of stdin and stdout. From here on the plug-ins don't have them: what they print goes to stderr.
// False: there's nobody at the other end.
bool takePipes();
bool read(void* to, size_t bytes);              // all of it, or false: the client is gone
bool write(const void* from, size_t bytes);

// The main thread's loop, for good; started is called in it first.
void run(const std::function<void()>& started);
void later(std::function<void()> task);         // from any thread: on the main thread, in order, one at a time
void turn(double seconds);                      // in such a task: let the system's and the plug-ins' own work go on
[[noreturn]] void leave();                      // at once, whatever the plug-ins are doing

void raise();                                   // this thread makes the sound: ahead of other work

// Gets a plug-in's file ready for the SDK's Module::create; path becomes what that takes.
bool open(std::string& path, std::string& error);

// A window for a plug-in's view. Main thread.
class Window {
public:
    static const char* const Kind;              // of the view, for IPlugView
    // closed: the player closed it; may destroy it
    static std::unique_ptr<Window> create(const std::string& title, int width, int height, std::function<void()> closed);
    virtual ~Window() = default;
    virtual void* view() = 0;
    virtual void resize(int width, int height) = 0;
    virtual void show() = 0;                    // in front of the game
};

}
