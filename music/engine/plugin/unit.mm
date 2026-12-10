// The VST3 side. Everything the SDK implements (module entry, host context, event and parameter queues, the
// component/controller connection, preset files) is the SDK's.
#include "unit.h"

#import <AppKit/AppKit.h>

#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstring>
#include <deque>
#include <iostream>
#include <map>
#include <mutex>
#include <vector>
#include <dispatch/dispatch.h>
#include <CoreFoundation/CoreFoundation.h>
#include <unistd.h>

#include "pluginterfaces/base/funknownimpl.h"
#include "pluginterfaces/gui/iplugview.h"
#include "pluginterfaces/vst/ivstaudioprocessor.h"
#include "pluginterfaces/vst/ivstcomponent.h"
#include "pluginterfaces/vst/ivsteditcontroller.h"
#include "pluginterfaces/vst/ivstmidicontrollers.h"
#include "pluginterfaces/vst/ivstprocesscontext.h"
#include "pluginterfaces/vst/vstspeaker.h"
#include "public.sdk/source/common/memorystream.h"
#include "public.sdk/source/vst/hosting/eventlist.h"
#include "public.sdk/source/vst/hosting/hostclasses.h"
#include "public.sdk/source/vst/hosting/module.h"
#include "public.sdk/source/vst/hosting/parameterchanges.h"
#include "public.sdk/source/vst/hosting/plugprovider.h"
#include "public.sdk/source/vst/hosting/processdata.h"
#include "public.sdk/source/vst/vstpresetfile.h"

using namespace Steinberg;
using namespace Steinberg::Vst;

@interface JunimoWindowDelegate : NSObject <NSWindowDelegate>
@property(nonatomic, copy) void (^closing)(void);
@end
@implementation JunimoWindowDelegate
- (void)windowWillClose:(NSNotification*)notification {
    if (self.closing) self.closing();
}
@end

namespace junimo {
namespace {

constexpr int MaxEvents = 2048;
constexpr int Controllers = 130;   // 0-127, 128 channel pressure, 129 pitch bend

struct Message {
    int64_t sample;
    uint8_t status, a, b;
};

// The component handler outlives the unit if the plug-in keeps it, so it only holds a pointer the unit clears.
class Handler : public U::Implements<U::Directly<IComponentHandler>> {
public:
    Unit::Impl* owner = nullptr;
    tresult PLUGIN_API beginEdit(ParamID) override { return kResultOk; }
    tresult PLUGIN_API endEdit(ParamID) override { return kResultOk; }
    tresult PLUGIN_API performEdit(ParamID id, ParamValue value) override;
    tresult PLUGIN_API restartComponent(int32 flags) override;
};

class Frame : public U::Implements<U::Directly<IPlugFrame>> {
public:
    __weak NSWindow* window;
    tresult PLUGIN_API resizeView(IPlugView* view, ViewRect* size) override {
        NSWindow* w = window;
        if (!w || !size) return kResultFalse;
        NSRect frame = [w frameRectForContentRect:NSMakeRect(0, 0, size->getWidth(), size->getHeight())];
        frame.origin = NSMakePoint(w.frame.origin.x, NSMaxY(w.frame) - frame.size.height);   // the top stays put
        [w setFrame:frame display:YES];
        view->onSize(size);
        return kResultOk;
    }
};

}  // namespace

struct Unit::Impl {
    Config config;
    Notify notify;
    Delayed delayed;
    std::string name;
    VST3::Hosting::Module::Ptr module;
    VST3::UID classId;
    IPtr<PlugProvider> provider;
    IPtr<IComponent> component;
    IPtr<IEditController> controller;
    IPtr<IAudioProcessor> processor;
    IPtr<Handler> handler;
    uint32_t latency = 0;
    bool active = false;
    bool audible = false;

    IPtr<IPlugView> view;
    IPtr<Frame> frame;
    NSWindow* window = nil;
    JunimoWindowDelegate* delegate = nil;
    std::function<void()> closed;

    void dropEditor() {                     // main thread
        if (!view) return;
        view->setFrame(nullptr);
        view->removed();
        view = nullptr;
        frame = nullptr;
        NSWindow* w = window;
        window = nil;
        w.delegate = nil;
        delegate = nil;
        [w orderOut:nil];
        [NSApp setActivationPolicy:NSApplicationActivationPolicyProhibited];
        if (auto done = std::move(closed)) { closed = nullptr; done(); }
    }

    std::mutex lock;                        // process() against reconfiguration
    HostProcessData data;
    ProcessContext context {};
    EventList events {MaxEvents};
    ParameterChanges paramsIn {256}, paramsOut {256};
    ParamID mapping[16][Controllers];

    std::mutex editsLock;
    std::vector<std::pair<ParamID, ParamValue>> edits;      // from the plug-in's own window

    std::deque<Message> queue;              // render thread, in sample order
    uint8_t held[16][128] = {};
    bool pedal[16][6] = {};                 // CC64-69: down
    std::map<int, bool> said;               // one notice per kind of trouble

    void once(int key, const std::string& text) {
        if (!said[key]) { said[key] = true; notify(text); }
    }

    bool configure(std::string& error) {
        int32 ins = component->getBusCount(kAudio, kInput), outs = component->getBusCount(kAudio, kOutput);
        if (outs < 1) { error = "the plug-in has no audio output"; return false; }
        std::vector<SpeakerArrangement> in(ins), out(outs);
        for (int32 i = 0; i < ins; i++) processor->getBusArrangement(kInput, i, in[i]);
        for (int32 i = 0; i < outs; i++) processor->getBusArrangement(kOutput, i, out[i]);
        out[0] = SpeakerArr::kStereo;
        processor->setBusArrangements(ins ? in.data() : nullptr, ins, out.data(), outs);   // keeps its own if refused
        for (int32 i = 0; i < ins; i++) component->activateBus(kAudio, kInput, i, false);
        for (int32 i = 0; i < outs; i++) component->activateBus(kAudio, kOutput, i, i == 0);
        for (int32 i = 0; i < component->getBusCount(kEvent, kInput); i++) component->activateBus(kEvent, kInput, i, i == 0);
        ProcessSetup setup {config.offline ? kOffline : kRealtime, kSample32, Slice, config.rate};
        if (processor->setupProcessing(setup) != kResultOk) { error = "setupProcessing failed"; return false; }
        data.prepare(*component, Slice, kSample32);
        data.processMode = setup.processMode;
        data.numSamples = Slice;
        data.inputEvents = &events;
        data.inputParameterChanges = &paramsIn;
        data.outputParameterChanges = &paramsOut;
        data.processContext = &context;
        if (component->setActive(true) != kResultOk) { error = "setActive failed"; return false; }
        processor->setProcessing(true);     // optional for the plug-in
        active = true;
        latency = processor->getLatencySamples();
        return true;
    }

    void deactivate() {
        if (!active) return;
        processor->setProcessing(false);
        component->setActive(false);
        active = false;
    }

    void map() {
        auto midiMapping = U::cast<IMidiMapping>(controller);
        for (int channel = 0; channel < 16; channel++)
            for (int number = 0; number < Controllers; number++) {
                ParamID id = kNoParamId;
                if (!midiMapping || midiMapping->getMidiControllerAssignment(0, int16(channel), CtrlNumber(number), id) != kResultTrue)
                    id = kNoParamId;
                mapping[channel][number] = id;
            }
    }

    void restart(int32 flags) {            // main thread
        std::lock_guard<std::mutex> guard(lock);
        if (flags & (kReloadComponent | kIoChanged | kLatencyChanged)) {
            uint32_t before = latency;
            deactivate();
            std::string error;
            if (!configure(error)) notify("reconfiguring failed: " + error);
            else notify("reconfigured, latency " + std::to_string(latency));
            if (latency != before) delayed(latency);
        }
        if (flags & kMidiCCAssignmentChanged) map();
    }

    // ---- render thread ----

    bool addEvent(Event& event) {
        event.busIndex = 0;
        event.sampleOffset = 0;
        return events.addEvent(event) == kResultOk;
    }

    bool noteOn(int channel, int key, int velocity) {
        Event e {};
        e.type = Event::kNoteOnEvent;
        e.noteOn.channel = int16(channel);
        e.noteOn.pitch = int16(key);
        e.noteOn.velocity = float(velocity) / 127.f;
        e.noteOn.noteId = -1;
        if (!addEvent(e)) return false;
        if (held[channel][key] < 255) held[channel][key]++;
        return true;
    }

    bool noteOff(int channel, int key, int velocity) {
        Event e {};
        e.type = Event::kNoteOffEvent;
        e.noteOff.channel = int16(channel);
        e.noteOff.pitch = int16(key);
        e.noteOff.velocity = float(velocity) / 127.f;
        e.noteOff.noteId = -1;
        if (!addEvent(e)) return false;
        if (held[channel][key]) held[channel][key]--;
        return true;
    }

    bool setController(int channel, int number, ParamValue value) {
        ParamID id = mapping[channel][number];
        if (id == kNoParamId) { once(number, "the plug-in takes no controller " + std::to_string(number)); return false; }
        int32 index = 0;
        if (auto* points = paramsIn.addParameterData(id, index)) points->addPoint(0, value, index);
        return true;
    }

    // Moves the messages due at this slice into it. A slice applies controllers before notes, and one value per
    // controller; where that would change the order of a pedal, the rest waits for the next slice.
    void take(int64_t base) {
        bool switched[16][6] = {};
        bool released = false;
        while (!queue.empty() && queue.front().sample <= base) {
            const Message m = queue.front();
            int kind = m.status & 0xF0, channel = m.status & 0x0F;
            if (kind == 0x90 && m.b > 0) {
                if (!noteOn(channel, m.a, m.b)) break;
            } else if (kind == 0x80 || kind == 0x90) {
                if (!noteOff(channel, m.a, kind == 0x80 ? m.b : 64)) break;
                released = true;
            } else if (kind == 0xB0 && (m.a == 120 || m.a == 123)) {
                for (int key = 0; key < 128; key++)
                    while (held[channel][key])
                        if (!noteOff(channel, key, 64)) return;    // the rest next slice
                if (m.a == 120)
                    for (int p : {64, 66})
                        if (pedal[channel][p - 64]) { setController(channel, p, 0); pedal[channel][p - 64] = false; }
                released = true;
            } else if (kind == 0xB0) {
                if (m.a >= 64 && m.a <= 69) {
                    int p = m.a - 64;
                    bool down = m.b >= 64;
                    if (down != pedal[channel][p]) {
                        if (switched[channel][p] || (down && released)) break;
                        switched[channel][p] = true;
                        pedal[channel][p] = down;
                    }
                }
                if (m.a < 128) setController(channel, m.a, m.b / 127.0);
            } else if (kind == 0xA0) {
                Event e {};
                e.type = Event::kPolyPressureEvent;
                e.polyPressure.channel = int16(channel);
                e.polyPressure.pitch = int16(m.a);
                e.polyPressure.pressure = float(m.b) / 127.f;
                e.polyPressure.noteId = -1;
                if (!addEvent(e)) break;
            } else if (kind == 0xD0) {
                setController(channel, kAfterTouch, m.a / 127.0);
            } else if (kind == 0xE0) {
                setController(channel, kPitchBend, ((m.b << 7) | m.a) / 16383.0);
            } else {
                once(1000 + kind, "ignored a MIDI message of status " + std::to_string(kind));
            }
            queue.pop_front();
        }
    }

    // Runs silent time at real speed, with the run loop turning so the instrument's own loading can proceed;
    // returns the loudest sample. (Main thread, before the unit is handed to the render thread.)
    float idle(double seconds) {
        float block[Slice * 2], peak = 0;
        CFAbsoluteTime began = CFAbsoluteTimeGetCurrent();
        for (int64_t done = 0; done < int64_t(seconds * config.rate); done += Slice) {
            run(0, block);
            for (float v : block) peak = std::max(peak, std::fabs(v));
            double ahead = done / config.rate - (CFAbsoluteTimeGetCurrent() - began);
            CFRunLoopRunInMode(kCFRunLoopDefaultMode, ahead > 0 ? ahead : 0, false);
        }
        return peak;
    }

    // Loaded isn't audible: samples may still be coming from the disk, or no patch is chosen. Try quiet notes
    // across the keyboard until something sounds, then let it die away.
    bool probe(double patience) {
        for (CFAbsoluteTime began = CFAbsoluteTimeGetCurrent(); CFAbsoluteTimeGetCurrent() - began < patience;) {
            for (int key : {36, 48, 60, 72}) queue.push_back({0, 0x90, uint8_t(key), 40});
            float peak = idle(0.3);
            for (int key : {36, 48, 60, 72}) queue.push_back({0, 0x80, uint8_t(key), 64});
            peak = std::max(peak, idle(0.3));
            if (peak > 1e-4f) {
                for (int quiet = 0; quiet < 20 && idle(0.25) > 1e-4f; quiet++) {}
                return true;
            }
        }
        return false;
    }

    void run(int64_t base, float* out) {    // the lock is held
        events.clear();
        paramsIn.clearQueue();
        paramsOut.clearQueue();
        {
            std::unique_lock<std::mutex> guard(editsLock, std::try_to_lock);
            if (guard.owns_lock()) {
                for (auto& edit : edits) {
                    int32 index = 0;
                    if (auto* points = paramsIn.addParameterData(edit.first, index)) points->addPoint(0, edit.second, index);
                }
                edits.clear();
            }
        }
        take(base);
        for (int32 bus = 0; bus < data.numInputs; bus++) {
            for (int32 c = 0; c < data.inputs[bus].numChannels; c++)
                std::memset(data.inputs[bus].channelBuffers32[c], 0, Slice * sizeof(float));
            data.inputs[bus].silenceFlags = (uint64(1) << data.inputs[bus].numChannels) - 1;
        }
        for (int32 bus = 0; bus < data.numOutputs; bus++) {
            for (int32 c = 0; c < data.outputs[bus].numChannels; c++)
                std::memset(data.outputs[bus].channelBuffers32[c], 0, Slice * sizeof(float));
            data.outputs[bus].silenceFlags = 0;
        }
        context.state = ProcessContext::kPlaying | ProcessContext::kTempoValid | ProcessContext::kTimeSigValid |
                        ProcessContext::kContTimeValid | ProcessContext::kProjectTimeMusicValid;
        context.sampleRate = config.rate;
        context.projectTimeSamples = context.continousTimeSamples = base;
        context.tempo = 120;
        context.projectTimeMusic = double(base) / config.rate * 2;
        context.timeSigNumerator = context.timeSigDenominator = 4;
        if (processor->process(data) != kResultOk) once(2000, "process() failed");
        const AudioBusBuffers& main = data.outputs[0];
        const float* left = main.numChannels > 0 ? main.channelBuffers32[0] : nullptr;
        const float* right = main.numChannels > 1 ? main.channelBuffers32[1] : left;
        for (int f = 0; f < Slice; f++) {
            float l = left ? left[f] : 0, r = right ? right[f] : 0;
            if (!std::isfinite(l) || !std::isfinite(r)) { once(2001, "the plug-in put out a NaN or infinity"); l = r = 0; }
            out[2 * f] = l;
            out[2 * f + 1] = r;
        }
    }
};

namespace {

tresult PLUGIN_API Handler::performEdit(ParamID id, ParamValue value) {
    if (owner) {
        std::lock_guard<std::mutex> guard(owner->editsLock);
        owner->edits.emplace_back(id, value);
    }
    return kResultOk;
}

tresult PLUGIN_API Handler::restartComponent(int32 flags) {
    addRef();                       // keeps the handler until the main thread has looked
    dispatch_async(dispatch_get_main_queue(), ^{
        if (owner) owner->restart(flags);
        release();
    });
    return kResultOk;
}

std::map<std::string, VST3::Hosting::Module::Ptr>& modules() {   // never unloaded: instruments don't expect it
    static auto* map = new std::map<std::string, VST3::Hosting::Module::Ptr>();
    return *map;
}

}  // namespace

Unit::Unit() : impl(new Impl()) {}

Unit::~Unit() {
    impl->closed = nullptr;
    impl->dropEditor();
    if (impl->handler) impl->handler->owner = nullptr;
    if (impl->processor) impl->deactivate();
    if (impl->controller) impl->controller->setComponentHandler(nullptr);
    impl->data.unprepare();
    impl->processor = nullptr;
    impl->component = nullptr;
    impl->controller = nullptr;
    impl->provider = nullptr;       // disconnects and terminates
}

std::unique_ptr<Unit> Unit::load(const std::string& path, const std::string& preset, const Config& config,
                                 Notify notify, Delayed delayed, std::string& error) {
    static IPtr<HostApplication> host = owned(new HostApplication());
    PluginContextFactory::instance().setPluginContext(host);
    PlugProvider::setErrorStream(&std::cerr);

    std::unique_ptr<Unit> unit(new Unit());
    Impl& u = *unit->impl;
    u.config = config;
    u.notify = notify;
    u.delayed = delayed;

    u.module = modules()[path];
    if (!u.module) {
        u.module = VST3::Hosting::Module::create(path, error);
        if (!u.module) return nullptr;
        modules()[path] = u.module;
    }
    auto factory = u.module->getFactory();
    factory.setHostContext(host);
    for (auto& info : factory.classInfos()) {
        if (info.category() != kVstAudioEffectClass) continue;
        bool instrument = info.subCategoriesString().find("Instrument") != std::string::npos;
        if (u.name.empty() || instrument) {
            u.classId = info.ID();
            u.name = info.name();
            u.provider = owned(new PlugProvider(factory, info, true));
        }
        if (instrument) break;
    }
    if (!u.provider || !u.provider->initialize()) { error = "no instrument could be created from " + path; return nullptr; }
    u.component = u.provider->getComponentPtr();
    u.controller = u.provider->getControllerPtr();
    u.processor = U::cast<IAudioProcessor>(u.component);
    if (!u.component || !u.controller || !u.processor) { error = "the plug-in is incomplete"; return nullptr; }
    if (u.processor->canProcessSampleSize(kSample32) != kResultOk) { error = "no 32-bit processing"; return nullptr; }
    if (u.component->getBusCount(kEvent, kInput) == 0) { error = u.name + " takes no notes: it isn't an instrument"; return nullptr; }

    u.handler = owned(new Handler());
    u.handler->owner = &u;
    u.controller->setComponentHandler(u.handler);
    MemoryStream state;
    if (u.component->getState(&state) == kResultOk) {
        state.seek(0, IBStream::kIBSeekSet, nullptr);
        u.controller->setComponentState(&state);
    }
    if (!preset.empty()) {
        IPtr<IBStream> stream = owned(FileStream::open(preset.c_str(), "rb"));
        if (!stream) { error = "can't read " + preset; return nullptr; }
        if (!PresetFile::loadPreset(stream, FUID::fromTUID(u.classId.data()), u.component, u.controller)) {
            error = preset + " is not a preset of " + u.name;
            return nullptr;
        }
    }
    if (!u.configure(error)) return nullptr;
    u.map();

    u.idle(config.warmMs / 1000.0);
    // without a preset there may be nothing to hear (Keyscape starts empty): don't wait long for it
    u.audible = u.probe(preset.empty() ? 2 : 45);
    if (!u.audible) u.notify("loaded, but silent: no patch is chosen, or its samples can't be read");
    return unit;
}

bool Unit::save(const std::string& preset, std::string& error) {
    std::string partial = preset + ".new";
    {
        IPtr<IBStream> stream = owned(FileStream::open(partial.c_str(), "wb"));
        if (!stream) { error = "can't write " + partial; return false; }
        if (!PresetFile::savePreset(stream, FUID::fromTUID(impl->classId.data()), impl->component, impl->controller)) {
            error = "the plug-in's state couldn't be saved";
            return false;
        }
    }
    if (std::rename(partial.c_str(), preset.c_str()) != 0) { error = "can't replace " + preset; return false; }
    return true;
}

bool Unit::openEditor(std::function<void()> closed, std::string& error) {
    Impl& u = *impl;
    if (u.view) {
        [u.window makeKeyAndOrderFront:nil];
        [NSApp activateIgnoringOtherApps:YES];
        return true;
    }
    IPtr<IPlugView> view = owned(u.controller->createView(ViewType::kEditor));
    if (!view || view->isPlatformTypeSupported(kPlatformTypeNSView) != kResultTrue) {
        error = "the plug-in has no window";
        return false;
    }
    ViewRect size {0, 0, 800, 600};
    view->getSize(&size);
    NSWindow* window = [[NSWindow alloc]
        initWithContentRect:NSMakeRect(0, 0, size.getWidth(), size.getHeight())
                  styleMask:NSWindowStyleMaskTitled | NSWindowStyleMaskClosable | NSWindowStyleMaskMiniaturizable
                    backing:NSBackingStoreBuffered
                      defer:NO];
    window.releasedWhenClosed = NO;
    window.title = [NSString stringWithUTF8String:u.name.c_str()];
    window.level = NSFloatingWindowLevel;       // over the game, fullscreen too
    window.collectionBehavior = NSWindowCollectionBehaviorCanJoinAllSpaces | NSWindowCollectionBehaviorFullScreenAuxiliary;
    u.frame = owned(new Frame());
    u.frame->window = window;
    view->setFrame(u.frame);
    [NSApp setActivationPolicy:NSApplicationActivationPolicyAccessory];
    if (view->attached((__bridge void*)window.contentView, kPlatformTypeNSView) != kResultOk) {
        view->setFrame(nullptr);
        u.frame = nullptr;
        [NSApp setActivationPolicy:NSApplicationActivationPolicyProhibited];
        error = "the plug-in's window couldn't be opened";
        return false;
    }
    u.view = view;
    u.window = window;
    u.closed = std::move(closed);
    u.delegate = [[JunimoWindowDelegate alloc] init];
    Impl* self = impl.get();
    u.delegate.closing = ^{ self->dropEditor(); };
    window.delegate = u.delegate;
    [window center];
    [window makeKeyAndOrderFront:nil];
    [NSApp activateIgnoringOtherApps:YES];
    return true;
}

void Unit::closeEditor() { impl->dropEditor(); }
bool Unit::audible() const { return impl->audible; }

const std::string& Unit::name() const { return impl->name; }
uint32_t Unit::latency() const { return impl->latency; }

uint8_t Unit::pedals() const {
    uint8_t bits = 0;
    int numbers[3] = {64, 66, 67};
    for (int i = 0; i < 3; i++)
        if (impl->mapping[0][numbers[i]] != kNoParamId) bits |= 1 << i;
    return bits;
}

void Unit::midi(int64_t sample, const uint8_t* bytes, int length) {
    Message m {sample, bytes[0], uint8_t(length > 1 ? bytes[1] & 0x7F : 0), uint8_t(length > 2 ? bytes[2] & 0x7F : 0)};
    auto at = impl->queue.end();
    while (at != impl->queue.begin() && std::prev(at)->sample > sample) --at;
    impl->queue.insert(at, m);
}

void Unit::process(int64_t base, float* out) {
    std::unique_lock<std::mutex> guard(impl->lock, std::defer_lock);
    if (impl->config.offline) guard.lock();                      // offline results must not depend on timing
    else if (!guard.try_lock()) { std::memset(out, 0, Slice * 2 * sizeof(float)); return; }
    if (!impl->active) { std::memset(out, 0, Slice * 2 * sizeof(float)); return; }
    impl->run(base, out);
}

}  // namespace junimo
