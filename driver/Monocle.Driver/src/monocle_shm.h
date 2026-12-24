#pragma once

#include <cstddef>
#include <cstdint>

namespace monocle {

constexpr uint32_t kShmMagic = 0x4D4E434Cu; // 'MNCL'
constexpr uint32_t kShmVersion = 1u;
constexpr uint32_t kHapticRingCapacity = 64u;
constexpr uint32_t kHapticRingMask = kHapticRingCapacity - 1u;
constexpr const char* kHostRunningEventName = "Local\\MonocleHostRunning";
constexpr const char* kForceDriverEnvVar = "MONOCLE_FORCE_DRIVER";

// ShmPose::flags
constexpr uint32_t kPoseFlagConnected = 1u << 0;
constexpr uint32_t kPoseFlagProximity = 1u << 1;

// ShmControllerInput::buttonsMask
constexpr uint32_t kBtnSystemClick = 1u << 0;
constexpr uint32_t kBtnMenuClick = 1u << 1;
constexpr uint32_t kBtnPrimaryClick = 1u << 2;
constexpr uint32_t kBtnSecondaryClick = 1u << 3;
constexpr uint32_t kBtnJoystickClick = 1u << 4;
constexpr uint32_t kBtnThumbRestTouch = 1u << 5;
constexpr uint32_t kBtnTriggerClick = 1u << 6;
constexpr uint32_t kBtnTriggerTouch = 1u << 7;
constexpr uint32_t kBtnGripClick = 1u << 8;
constexpr uint32_t kBtnGripTouch = 1u << 9;
constexpr uint32_t kBtnPrimaryTouch = 1u << 10;
constexpr uint32_t kBtnSecondaryTouch = 1u << 11;
constexpr uint32_t kBtnJoystickTouch = 1u << 12;
constexpr uint32_t kBtnExplicitFingerCurls = 1u << 13;

// ShmTelemetryBlock::driverFlags
constexpr uint32_t kDriverFlagActive = 1u << 0;
constexpr uint32_t kDriverFlagHmdConnected = 1u << 1;
constexpr uint32_t kDriverFlagLeftConnected = 1u << 2;
constexpr uint32_t kDriverFlagRightConnected = 1u << 3;
constexpr uint32_t kDriverFlagDashboardActive = 1u << 4;
constexpr uint32_t kDriverFlagSceneAppActive = 1u << 5;
constexpr uint32_t kDriverFlagDashboardOrHomeActive = 1u << 6;

struct ShmPose {
    double pos[3];
    double rot[4]; // x, y, z, w
    float vel[3];
    float angVel[3];
    uint32_t flags;
    uint32_t reserved;
};

struct ShmControllerInput {
    float trigger;
    float grip;
    float joystickX;
    float joystickY;
    uint32_t buttonsMask;
    float fingerCurls[5]; // thumb, index, middle, ring, pinky
    uint32_t reserved0;
    uint32_t reserved1;
};

struct ShmHostBlock {
    uint64_t seqLock;
    uint64_t timestampUs;
    ShmPose hmd;
    ShmPose leftHand;
    ShmPose rightHand;
    ShmControllerInput leftInput;
    ShmControllerInput rightInput;
    uint32_t userActivitySeq;
    uint32_t reserved;
};

struct ShmTelemetryBlock {
    uint64_t presentFrameCount;
    uint64_t vsyncFrameCount;
    uint64_t sharedTextureHandle;
    uint32_t textureWidth;
    uint32_t textureHeight;
    uint32_t eyeWidth;
    uint32_t eyeHeight;
    uint32_t refreshRateMilliHz;
    uint32_t hmdObjectId;
    uint32_t leftObjectId;
    uint32_t rightObjectId;
    float horizontalFovDeg;
    uint32_t driverFlags;
    uint64_t hapticWriteIndex;
    uint64_t driverHeartbeatTick;
    uint64_t driverHeartbeatUs;
    uint8_t reserved[40];
};

struct ShmHapticEvent {
    uint64_t sequence;
    uint64_t timestampUs;
    uint32_t hand; // 0 = Left, 1 = Right
    float durationSec;
    float frequencyHz;
    float amplitude;
};

struct ShmHeader {
    uint32_t magic;
    uint32_t version;
    uint32_t structSize;
    uint32_t reserved0;
    uint64_t driverPid;
    uint64_t hostPid;
    uint32_t desiredDisplayWidth;       // 0 = use settings/env/default
    uint32_t desiredDisplayHeight;      // 0 = use settings/env/default
    uint32_t desiredRefreshRateMilliHz; // 0 = use settings/env/default
    uint32_t reserved1;
    uint8_t reserved[16];
};

struct MonocleShmRegion {
    ShmHeader header;
    ShmHostBlock host;
    ShmTelemetryBlock telemetry;
    ShmHapticEvent haptics[kHapticRingCapacity];
};

static_assert(sizeof(ShmHeader) == 64, "ShmHeader must be 64 bytes");
static_assert(sizeof(ShmPose) == 88, "ShmPose must be 88 bytes");
static_assert(sizeof(ShmControllerInput) == 48, "ShmControllerInput must be 48 bytes");
static_assert(sizeof(ShmHostBlock) == 384, "ShmHostBlock must be 384 bytes");
static_assert(sizeof(ShmTelemetryBlock) == 128, "ShmTelemetryBlock must be 128 bytes");
static_assert(sizeof(ShmHapticEvent) == 32, "ShmHapticEvent must be 32 bytes");
static_assert(offsetof(MonocleShmRegion, header) == 0, "header offset mismatch");
static_assert(offsetof(MonocleShmRegion, host) == 64, "host offset mismatch");
static_assert(offsetof(MonocleShmRegion, telemetry) == 448, "telemetry offset mismatch");
static_assert(offsetof(MonocleShmRegion, haptics) == 576, "haptics offset mismatch");
static_assert(sizeof(MonocleShmRegion) == 2624, "MonocleShmRegion must be 2624 bytes");

} // namespace monocle
