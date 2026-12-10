# junimo-vst3, the VST3 host (DESIGN.md), for Apple silicon and Intel. The game runs under Rosetta, where a program it
# starts would run too: VstHost starts this one the Mac's own way.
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

HOSTING = $(SDK)/public.sdk/source/vst/hosting
SDK_SOURCES = \
  $(SDK)/pluginterfaces/base/funknown.cpp $(SDK)/pluginterfaces/base/coreiids.cpp \
  $(SDK)/pluginterfaces/base/conststringtable.cpp $(SDK)/pluginterfaces/base/ustring.cpp \
  $(SDK)/base/source/fobject.cpp $(SDK)/base/source/fstring.cpp $(SDK)/base/source/fdebug.cpp \
  $(SDK)/base/source/baseiids.cpp $(SDK)/base/source/updatehandler.cpp $(SDK)/base/source/fbuffer.cpp \
  $(SDK)/base/source/fstreamer.cpp $(SDK)/base/thread/source/flock.cpp $(SDK)/base/thread/source/fcondition.cpp \
  $(SDK)/public.sdk/source/common/memorystream.cpp $(SDK)/public.sdk/source/common/commonstringconvert.cpp \
  $(SDK)/public.sdk/source/common/commoniids.cpp \
  $(SDK)/public.sdk/source/vst/vstinitiids.cpp $(SDK)/public.sdk/source/vst/vstpresetfile.cpp \
  $(SDK)/public.sdk/source/vst/utility/stringconvert.cpp

HOST_SOURCES = main.mm unit.mm $(SDK_SOURCES) \
  $(HOSTING)/connectionproxy.cpp $(HOSTING)/eventlist.cpp $(HOSTING)/hostclasses.cpp $(HOSTING)/module.cpp \
  $(HOSTING)/parameterchanges.cpp $(HOSTING)/pluginterfacesupport.cpp $(HOSTING)/plugprovider.cpp \
  $(HOSTING)/processdata.cpp $(HOSTING)/module_mac.mm $(SDK)/public.sdk/source/common/threadchecker_mac.mm

objects = $(addprefix $(BUILD)/,$(addsuffix .o,$(subst /,_,$(1))))

$(OUT)/junimo-vst3: $(call objects,$(HOST_SOURCES))
	@mkdir -p $(OUT)
	$(LINK) -o $@ $^ -framework AppKit -framework Foundation
	codesign --force --sign - --identifier link1412.junimo-vst3 $@

define COMPILE
$(BUILD)/$(subst /,_,$(1)).o: $(1) unit.h
	@mkdir -p $(BUILD)
	xcrun clang++ $$(FLAGS) -c $$< -o $$@
endef
$(foreach s,$(HOST_SOURCES),$(eval $(call COMPILE,$(s))))

clean:
	rm -rf build build-* $(OUT)/junimo-vst3 $(OUT)/JunimoTest.vst3 $(OUT)/au_stream
.PHONY: clean

-include tests.mk
