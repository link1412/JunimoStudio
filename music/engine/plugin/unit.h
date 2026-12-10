#pragma once
// One VST3 instrument instance. See DESIGN.md.
#include <cstdint>
#include <functional>
#include <memory>
#include <string>

namespace junimo {

constexpr int Slice = 64;   // frames per process() call; messages take effect on this grid

struct Config {
    double rate = 44100;
    bool offline = false;
    int warmMs = 1000;      // silent processing after a load, so the instrument can bring its samples in
};

class Unit {
public:
    using Notify = std::function<void(const std::string&)>;
    using Delayed = std::function<void(uint32_t)>;              // its latency is another from now on

    // main thread
    static std::unique_ptr<Unit> load(const std::string& plugin, const std::string& preset, const Config&, Notify,
                                      Delayed, std::string& error);
    ~Unit();
    bool save(const std::string& preset, std::string& error);
    // the plug-in's own window; closed is called once, however it closes
    bool openEditor(std::function<void()> closed, std::string& error);
    void closeEditor();
    bool audible() const;                                       // a probe note came out when it loaded
    const std::string& name() const;
    uint32_t latency() const;
    uint8_t pedals() const;                                     // mapped by the plug-in: 1 CC64, 2 CC66, 4 CC67

    // render thread
    void midi(int64_t sample, const uint8_t* bytes, int length);
    void process(int64_t base, float* out);                     // Slice frames, interleaved stereo

    struct Impl;
private:
    Unit();
    std::unique_ptr<Impl> impl;
};

}
