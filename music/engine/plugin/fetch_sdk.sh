#!/bin/sh
# Fetches the VST3 SDK the host builds against, at a pinned release, into ./sdk (not committed). MIT since 3.8.
set -eu
cd "$(dirname "$0")"
TAG=v3.8.1_build_84
[ -d sdk/.git ] || git clone --quiet --depth 1 --branch "$TAG" https://github.com/steinbergmedia/vst3sdk.git sdk
git -C sdk submodule update --quiet --init --depth 1 base cmake pluginterfaces public.sdk
