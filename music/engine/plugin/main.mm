// junimo-vst3: VST3 instruments for the mod and the film tools, over stdin/stdout. Protocol and design: DESIGN.md.
//   junimo-vst3 [--rate 44100] [--offline 0|1] [--pace x] [--warm ms]
// The main thread runs the application loop (loading, presets); a render thread reads commands and renders.
#import <AppKit/AppKit.h>
#include <array>
#include <chrono>
#include <csignal>
#include <cstring>
#include <map>
#include <mutex>
#include <set>
#include <thread>
#include <vector>
#include <pthread.h>
#include <unistd.h>
#if defined(__x86_64__)
#include <xmmintrin.h>
#endif

#include "unit.h"

using junimo::Config;
using junimo::Slice;
using junimo::Unit;

namespace {

constexpr uint32_t Version = 1;
constexpr uint16_t Host = 0xFFFF;

Config config;
double pace = 0;
int out = -1;
std::mutex outLock;

struct Body {
    std::vector<uint8_t> bytes;
    template <class T> Body& put(T v) {
        size_t n = bytes.size();
        bytes.resize(n + sizeof v);
        std::memcpy(bytes.data() + n, &v, sizeof v);
        return *this;
    }
    Body& str(const std::string& s) {
        put<uint32_t>(uint32_t(s.size()));
        bytes.insert(bytes.end(), s.begin(), s.end());
        return *this;
    }
};

bool writeAll(int fd, const void* p, size_t n) {
    for (auto* b = static_cast<const char*>(p); n;) {
        ssize_t done = write(fd, b, n);
        if (done <= 0) { if (done < 0 && errno == EINTR) continue; return false; }
        b += done;
        n -= size_t(done);
    }
    return true;
}

bool readAll(int fd, void* p, size_t n) {
    for (auto* b = static_cast<char*>(p); n;) {
        ssize_t done = read(fd, b, n);
        if (done <= 0) { if (done < 0 && errno == EINTR) continue; return false; }
        b += done;
        n -= size_t(done);
    }
    return true;
}

void send(char type, const Body& body) {
    std::lock_guard<std::mutex> guard(outLock);
    uint8_t head[5] = {uint8_t(type)};
    uint32_t length = uint32_t(body.bytes.size());
    std::memcpy(head + 1, &length, 4);
    if (writeAll(out, head, 5)) writeAll(out, body.bytes.data(), body.bytes.size());
}

void notice(uint16_t unit, const std::string& text) { send('N', Body().put(unit).str(text)); }

struct Reader {
    const uint8_t* p;
    size_t n;
    bool ok = true;
    template <class T> T get() {
        T v {};
        if (n < sizeof v) { ok = false; n = 0; return v; }
        std::memcpy(&v, p, sizeof v);
        p += sizeof v;
        n -= sizeof v;
        return v;
    }
    std::string str() {
        uint32_t length = get<uint32_t>();
        if (!ok || n < length) { ok = false; return {}; }
        std::string s(reinterpret_cast<const char*>(p), length);
        p += length;
        n -= length;
        return s;
    }
};

// Units are created and destroyed on the main thread; the render thread owns which ones it renders.
struct Strip {
    Unit* unit;
    std::array<float, Slice * 2> slice {};
};

std::mutex arrivedLock;
std::vector<std::pair<uint16_t, Unit*>> arrived;
std::set<uint16_t> loading;                 // render thread: asked for and not arrived

struct Server {
    std::map<uint16_t, Strip> strips;
    int64_t cached = -1;                    // start of the slice the strips hold
    bool pacing = false;
    int64_t paceBase = 0;
    std::chrono::steady_clock::time_point paceStart;
    bool lateSaid = false;

    static void destroy(Unit* unit) {
        dispatch_async(dispatch_get_main_queue(), ^{ delete unit; });
    }

    void collect() {
        std::lock_guard<std::mutex> guard(arrivedLock);
        for (auto& [id, unit] : arrived) {
            if (loading.erase(id) && unit) strips[id] = Strip {unit};
            else if (unit) destroy(unit);   // unloaded while it was loading
        }
        arrived.clear();
    }

    void render(int64_t start, uint32_t frames) {
        std::vector<std::vector<float>> audio(strips.size(), std::vector<float>(size_t(frames) * 2));
        for (int64_t t = start, end = start + frames; t < end;) {
            int64_t base = t - t % Slice;
            if (base != cached) {
                if (pace > 0) {
                    if (!pacing || base != cached + Slice) { pacing = true; paceBase = base; paceStart = std::chrono::steady_clock::now(); }
                    std::this_thread::sleep_until(paceStart + std::chrono::duration_cast<std::chrono::steady_clock::duration>(
                        std::chrono::duration<double>((base - paceBase) / (config.rate * pace))));
                }
                for (auto& [id, strip] : strips) strip.unit->process(base, strip.slice.data());
                cached = base;
            }
            int offset = int(t - base);
            int count = int(std::min<int64_t>(Slice - offset, end - t));
            size_t k = 0;
            for (auto& [id, strip] : strips)
                std::memcpy(audio[k++].data() + (t - start) * 2, strip.slice.data() + offset * 2, size_t(count) * 2 * sizeof(float));
            t += count;
        }
        Body body;
        body.put(start).put(frames).put(uint16_t(strips.size()));
        size_t k = 0;
        for (auto& [id, strip] : strips) {
            body.put(id);
            auto* p = reinterpret_cast<const uint8_t*>(audio[k].data());
            body.bytes.insert(body.bytes.end(), p, p + audio[k].size() * sizeof(float));
            k++;
        }
        send('A', body);
    }

    // returns false when asked to stop
    bool handle(char type, Reader& r) {
        collect();
        if (type == 'M') {
            auto id = r.get<uint16_t>();
            auto sample = r.get<int64_t>();
            auto length = r.get<uint8_t>();
            if (!r.ok || length < 1 || length > 3 || r.n != length) return true;
            auto found = strips.find(id);
            if (found == strips.end()) return true;             // not loaded (yet)
            if (cached >= 0 && sample <= cached && !lateSaid) { lateSaid = true; notice(id, "a message arrived after its time"); }
            found->second.unit->midi(sample, r.p, length);
        } else if (type == 'R') {
            auto start = r.get<int64_t>();
            auto frames = r.get<uint32_t>();
            if (r.ok && start >= 0 && frames > 0 && frames <= 1 << 16) render(start, frames);
        } else if (type == 'L') {
            auto id = r.get<uint16_t>();
            auto plugin = r.str(), preset = r.str();
            if (!r.ok) return true;
            if (strips.count(id) || loading.count(id)) {
                send('L', Body().put(id).put(uint8_t(0)).str("unit in use").put(uint32_t(0)).put(uint8_t(0)).put(uint8_t(0)));
                return true;
            }
            loading.insert(id);
            dispatch_async(dispatch_get_main_queue(), ^{
                std::string error;
                auto unit = Unit::load(plugin, preset, config, [id](const std::string& text) { notice(id, text); },
                                       [id](uint32_t latency) { send('D', Body().put(id).put(latency)); }, error);
                Body body;
                body.put(id).put(uint8_t(unit != nullptr)).str(unit ? unit->name() : error)
                    .put(unit ? unit->latency() : uint32_t(0)).put(unit ? unit->pedals() : uint8_t(0))
                    .put(uint8_t(unit && unit->audible()));
                {
                    std::lock_guard<std::mutex> guard(arrivedLock);
                    arrived.emplace_back(id, unit.release());
                }
                send('L', body);        // after the hand-over: the next command sees the unit
            });
        } else if (type == 'U') {
            auto id = r.get<uint16_t>();
            loading.erase(id);
            auto found = strips.find(id);
            if (found != strips.end()) { destroy(found->second.unit); strips.erase(found); }
        } else if (type == 'S') {
            auto id = r.get<uint16_t>();
            auto path = r.str();
            auto found = strips.find(id);
            Unit* unit = found == strips.end() ? nullptr : found->second.unit;
            dispatch_async(dispatch_get_main_queue(), ^{      // queued before any later destroy
                std::string error = "no such unit";
                bool ok = unit && unit->save(path, error);
                send('S', Body().put(id).put(uint8_t(ok)).str(ok ? "" : error));
            });
        } else if (type == 'E') {
            auto id = r.get<uint16_t>();
            auto open = r.get<uint8_t>();
            auto found = strips.find(id);
            Unit* unit = found == strips.end() ? nullptr : found->second.unit;
            dispatch_async(dispatch_get_main_queue(), ^{
                std::string error = "no such unit";
                if (unit && !open) { unit->closeEditor(); return; }
                bool ok = unit && unit->openEditor([id] { send('E', Body().put(id).put(uint8_t(0))); }, error);
                if (!ok) notice(id, error);
                send('E', Body().put(id).put(uint8_t(ok)));
            });
        } else if (type == 'Q') {
            return false;
        } else {
            notice(Host, "unknown command");
        }
        return true;
    }

    void run() {
        pthread_set_qos_class_self_np(QOS_CLASS_USER_INTERACTIVE, 0);
#if defined(__aarch64__)
        uint64_t fpcr;
        asm volatile("mrs %0, fpcr" : "=r"(fpcr));
        asm volatile("msr fpcr, %0" ::"r"(fpcr | (1ull << 24)));   // flush denormals
#elif defined(__x86_64__)
        _mm_setcsr(_mm_getcsr() | 0x8040);                         // the same
#endif
        std::vector<uint8_t> payload;
        for (;;) {
            uint8_t head[5];
            if (!readAll(STDIN_FILENO, head, 5)) break;
            uint32_t length;
            std::memcpy(&length, head + 1, 4);
            if (length > 1 << 20) break;
            payload.resize(length);
            if (!readAll(STDIN_FILENO, payload.data(), length)) break;
            Reader reader {payload.data(), payload.size()};
            if (!handle(char(head[0]), reader)) break;
        }
        // the client is gone or done: tear down, but never linger
        std::thread([] { sleep(5); _exit(0); }).detach();
        for (auto& [id, strip] : strips) destroy(strip.unit);
        dispatch_async(dispatch_get_main_queue(), ^{ _exit(0); });
    }
};

}  // namespace

int main(int argc, char** argv) {
    for (int i = 1; i + 1 < argc; i += 2) {
        std::string option = argv[i];
        if (option == "--rate") config.rate = atof(argv[i + 1]);
        else if (option == "--offline") config.offline = atoi(argv[i + 1]) != 0;
        else if (option == "--pace") pace = atof(argv[i + 1]);
        else if (option == "--warm") config.warmMs = atoi(argv[i + 1]);
        else { fprintf(stderr, "junimo-vst3: unknown option %s\n", argv[i]); return 2; }
    }
    out = dup(STDOUT_FILENO);               // the protocol's own; whatever plug-ins print goes to stderr
    dup2(STDERR_FILENO, STDOUT_FILENO);
    signal(SIGPIPE, SIG_IGN);
    @autoreleasepool {
        NSApplication* app = [NSApplication sharedApplication];
        [app setActivationPolicy:NSApplicationActivationPolicyProhibited];
        id activity = [[NSProcessInfo processInfo]
            beginActivityWithOptions:NSActivityUserInitiated | NSActivityLatencyCritical
                              reason:@"audio"];                       // no App Nap
        send('H', Body().put(Version).put(uint32_t(config.rate)));
        std::thread([] { static Server server; server.run(); }).detach();
        [app run];
        (void)activity;
    }
    return 0;
}
