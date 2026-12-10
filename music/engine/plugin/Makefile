# junimo-vst3, the VST3 host (DESIGN.md), for Apple silicon and Intel Macs; for Windows see build.cmd. The game runs under
# Rosetta, where a program it starts would run too: VstHost starts this one the Mac's own way.
#   ./fetch_sdk.sh && make -j4      -> ../../out/junimo-vst3
SAN ?=
NAME = $(if $(SAN),-$(firstword $(subst $(comma), ,$(SAN))))
comma := ,
OUT ?= ../../out$(if $(SAN),/vst3$(NAME))
BUILD = build$(NAME)
SDK = sdk
ARCHS ?= arm64 x86_64
TARGET = $(addprefix -arch ,$(ARCHS)) -mmacosx-version-min=11.0
SANITIZE = $(if $(SAN),-fsanitize=$(SAN) -fno-omit-frame-pointer -g)
LINK = xcrun clang++ $(TARGET) $(SANITIZE)
FLAGS = $(TARGET) -O2 -std=c++17 -fobjc-arc -DRELEASE=1 -DNDEBUG=1 -I$(SDK) $(SANITIZE)

# what the Mac's and Windows' (build.cmd) have in common is in the .txt files
SDK_SOURCES := $(shell cat sdk.txt)
HOST_SOURCES := $(shell cat host.txt) system_mac.mm $(SDK_SOURCES) \
  $(SDK)/public.sdk/source/vst/hosting/module_mac.mm $(SDK)/public.sdk/source/common/threadchecker_mac.mm

objects = $(addprefix $(BUILD)/,$(addsuffix .o,$(subst /,_,$(1))))

$(OUT)/junimo-vst3: $(call objects,$(HOST_SOURCES))
	@mkdir -p $(OUT)
	$(LINK) -o $@ $^ -framework AppKit -framework Foundation
	codesign --force --sign - --identifier link1412.junimo-vst3 $@

define COMPILE
$(BUILD)/$(subst /,_,$(1)).o: $(1) unit.h system.h
	@mkdir -p $(BUILD)
	xcrun clang++ $$(FLAGS) -c $$< -o $$@
endef
$(foreach s,$(HOST_SOURCES),$(eval $(call COMPILE,$(s))))

clean:
	rm -rf build build-* $(OUT)/junimo-vst3 $(OUT)/JunimoTest.vst3 $(OUT)/au_stream
.PHONY: clean

-include tests.mk au_stream.mk     # neither is in the public repo
