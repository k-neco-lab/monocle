#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#ifndef CREATE_WAITABLE_TIMER_HIGH_RESOLUTION
#define CREATE_WAITABLE_TIMER_HIGH_RESOLUTION 0x00000002
#endif

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstdarg>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <mutex>
#include <sstream>
#include <string>
#include <thread>
#include <unordered_map>
#include <vector>

#include "monocle_shm.h"
#include "openvr_driver.h"

namespace monocle {

constexpr double kPi = 3.14159265358979323846;
constexpr double kDegToRad = kPi / 180.0;
constexpr uint32_t kSkeletonBoneCount = 31;
constexpr uint64_t kUniverseId = 2;
constexpr uint32_t kMinDisplayWidth = 640u;
constexpr uint32_t kMaxDisplayWidth = 7680u;
constexpr uint32_t kMinDisplayHeight = 480u;
constexpr uint32_t kMaxDisplayHeight = 4320u;
constexpr float kMinRefreshHz = 45.0f;
constexpr float kMaxRefreshHz = 240.0f;

// Default widescreen 16:9 virtual HMD configuration (overridable via settings/env/SET_DISPLAY).
struct DisplaySettings {
    uint32_t renderWidth = 1920;
    uint32_t renderHeight = 1080;
    float horizontalFovDeg = 100.0f;
    float refreshRate = 144.0f;

    float AspectRatio() const {
        return static_cast<float>(renderWidth) / static_cast<float>(std::max<uint32_t>(1, renderHeight));
    }

    float TanHalfHorizontal() const {
        const double halfRad = static_cast<double>(horizontalFovDeg) * 0.5 * kDegToRad;
        return static_cast<float>(std::tan(halfRad));
    }

    float TanHalfVertical() const {
        return TanHalfHorizontal() / AspectRatio();
    }
};

inline int64_t SteadyNowNs() {
    return std::chrono::duration_cast<std::chrono::nanoseconds>(
               std::chrono::steady_clock::now().time_since_epoch())
        .count();
}

inline uint64_t SteadyNowUs() {
    return static_cast<uint64_t>(SteadyNowNs() / 1000);
}

// ============================================================================
// Logging
// ============================================================================
void DriverLog(const char* fmt, ...) {
    char buf[1024];
    va_list args;
    va_start(args, fmt);
    vsnprintf(buf, sizeof(buf), fmt, args);
    va_end(args);
    if (vr::VRDriverLog()) {
        vr::VRDriverLog()->Log(buf);
    }
}

// ============================================================================
// MSVC x64 C++ ABI-exact vtable definitions
//
// On Windows x64, MSVC passes `this` in RCX and hidden struct-return pointer
// (sret) in RDX for member functions returning >8B structs by value, whereas
// Itanium ABI (MinGW/x86_64-windows-gnu) swaps them (RCX=sret, RDX=this).
// By expressing OpenVR driver interfaces as explicit C vtable structs and
// writing sret methods as `Ret* fn(void* self, Ret* out, ...)`, Zig/Clang
// emits bit-for-bit MSVC x64 ABI machine code.
// ============================================================================
struct TrackedDeviceVTable {
    vr::EVRInitError (*Activate)(void* self, uint32_t unObjectId);
    void (*Deactivate)(void* self);
    void (*EnterStandby)(void* self);
    void* (*GetComponent)(void* self, const char* pchComponentNameAndVersion);
    void (*DebugRequest)(void* self, const char* pchRequest, char* pchResponseBuffer, uint32_t unResponseBufferSize);
    vr::DriverPose_t* (*GetPose)(void* self, vr::DriverPose_t* out);
};

struct DisplayComponentVTable {
    void (*GetWindowBounds)(void* self, int32_t* pnX, int32_t* pnY, uint32_t* pnWidth, uint32_t* pnHeight);
    bool (*IsDisplayOnDesktop)(void* self);
    bool (*IsDisplayRealDisplay)(void* self);
    void (*GetRecommendedRenderTargetSize)(void* self, uint32_t* pnWidth, uint32_t* pnHeight);
    void (*GetEyeOutputViewport)(void* self, vr::EVREye eEye, uint32_t* pnX, uint32_t* pnY, uint32_t* pnWidth, uint32_t* pnHeight);
    void (*GetProjectionRaw)(void* self, vr::EVREye eEye, float* pfLeft, float* pfRight, float* pfTop, float* pfBottom);
    vr::DistortionCoordinates_t* (*ComputeDistortion)(void* self, vr::DistortionCoordinates_t* out, vr::EVREye eEye, float fU, float fV);
    bool (*ComputeInverseDistortion)(void* self, vr::HmdVector2_t* pResult, vr::EVREye eEye, uint32_t unChannel, float fU, float fV);
};

struct VirtualDisplayVTable {
    void (*Present)(void* self, const vr::PresentInfo_t* pPresentInfo, uint32_t unPresentInfoSize);
    void (*WaitForPresent)(void* self);
    bool (*GetTimeSinceLastVsync)(void* self, float* pfSecondsSinceLastVsync, uint64_t* pulFrameCounter);
};

struct ServerProviderVTable {
    vr::EVRInitError (*Init)(void* self, vr::IVRDriverContext* pDriverContext);
    void (*Cleanup)(void* self);
    const char* const* (*GetInterfaceVersions)(void* self);
    void (*RunFrame)(void* self);
    bool (*ShouldBlockStandbyMode)(void* self);
    void (*EnterStandby)(void* self);
    void (*LeaveStandby)(void* self);
};

// ============================================================================
// Lock-Free SeqLock Pose Slot (zero-contention GetPose hot path)
// ============================================================================
struct LockFreePoseSlot {
    std::atomic<uint64_t> seq{0};
    vr::DriverPose_t pose{};

    void Store(const vr::DriverPose_t& next) {
        const uint64_t s = seq.load(std::memory_order_relaxed);
        seq.store(s + 1, std::memory_order_release);
        std::atomic_thread_fence(std::memory_order_release);
        pose = next;
        std::atomic_thread_fence(std::memory_order_release);
        seq.store(s + 2, std::memory_order_release);
    }

    vr::DriverPose_t Load() const {
        vr::DriverPose_t copy{};
        for (int attempt = 0; attempt < 16; ++attempt) {
            const uint64_t s1 = seq.load(std::memory_order_acquire);
            if ((s1 & 1ULL) != 0ULL) {
                YieldProcessor();
                continue;
            }
            copy = pose;
            std::atomic_thread_fence(std::memory_order_acquire);
            const uint64_t s2 = seq.load(std::memory_order_acquire);
            if (s1 == s2) {
                return copy;
            }
        }
        return copy;
    }
};

// ============================================================================
// Math, Pose & Quest 2 Touch Component Offset Helpers
// ============================================================================
vr::DriverPose_t MakePose(double px, double py, double pz,
                          double qx, double qy, double qz, double qw,
                          bool connected,
                          double vx = 0.0, double vy = 0.0, double vz = 0.0,
                          double wx = 0.0, double wy = 0.0, double wz = 0.0) {
    vr::DriverPose_t pose{};
    pose.poseTimeOffset = 0.0;
    pose.qWorldFromDriverRotation = {1.0, 0.0, 0.0, 0.0};
    pose.qDriverFromHeadRotation = {1.0, 0.0, 0.0, 0.0};

    const double norm = std::sqrt(qx * qx + qy * qy + qz * qz + qw * qw);
    if (norm < 1e-9 || !std::isfinite(norm)) {
        qx = 0.0;
        qy = 0.0;
        qz = 0.0;
        qw = 1.0;
    } else {
        qx /= norm;
        qy /= norm;
        qz /= norm;
        qw /= norm;
    }

    pose.vecPosition[0] = px;
    pose.vecPosition[1] = py;
    pose.vecPosition[2] = pz;
    pose.vecVelocity[0] = vx;
    pose.vecVelocity[1] = vy;
    pose.vecVelocity[2] = vz;
    pose.qRotation.w = qw;
    pose.qRotation.x = qx;
    pose.qRotation.y = qy;
    pose.qRotation.z = qz;
    pose.vecAngularVelocity[0] = wx;
    pose.vecAngularVelocity[1] = wy;
    pose.vecAngularVelocity[2] = wz;

    pose.deviceIsConnected = connected;
    pose.poseIsValid = connected;
    pose.willDriftInYaw = false;
    pose.shouldApplyHeadModel = false;
    pose.result = connected ? vr::TrackingResult_Running_OK : vr::TrackingResult_Uninitialized;
    return pose;
}

vr::DriverPose_t PoseFromShm(const ShmPose& src) {
    const bool connected = (src.flags & kPoseFlagConnected) != 0u;
    return MakePose(
        src.pos[0], src.pos[1], src.pos[2],
        src.rot[0], src.rot[1], src.rot[2], src.rot[3],
        connected,
        src.vel[0], src.vel[1], src.vel[2],
        src.angVel[0], src.angVel[1], src.angVel[2]);
}

vr::HmdMatrix34_t MakeIdentityMatrix34() {
    vr::HmdMatrix34_t m{};
    m.m[0][0] = 1.0f;
    m.m[1][1] = 1.0f;
    m.m[2][2] = 1.0f;
    return m;
}

// Builds a column-vector OpenVR HmdMatrix34_t from SteamVR component_local
// `origin` [ox, oy, oz] and `rotate_xyz` [rxDeg, ryDeg, rzDeg] (T = Trans * Rz * Ry * Rx).
vr::HmdMatrix34_t MakeLocalComponentMatrix34(float ox, float oy, float oz,
                                             float rxDeg, float ryDeg, float rzDeg) {
    const double rx = static_cast<double>(rxDeg) * kDegToRad;
    const double ry = static_cast<double>(ryDeg) * kDegToRad;
    const double rz = static_cast<double>(rzDeg) * kDegToRad;

    const double cx = std::cos(rx), sx = std::sin(rx);
    const double cy = std::cos(ry), sy = std::sin(ry);
    const double cz = std::cos(rz), sz = std::sin(rz);

    // R = Rz * Ry * Rx
    vr::HmdMatrix34_t m{};
    m.m[0][0] = static_cast<float>(cz * cy);
    m.m[0][1] = static_cast<float>(cz * sy * sx - sz * cx);
    m.m[0][2] = static_cast<float>(cz * sy * cx + sz * sx);
    m.m[0][3] = ox;

    m.m[1][0] = static_cast<float>(sz * cy);
    m.m[1][1] = static_cast<float>(sz * sy * sx + cz * cx);
    m.m[1][2] = static_cast<float>(sz * sy * cx - cz * sx);
    m.m[1][3] = oy;

    m.m[2][0] = static_cast<float>(-sy);
    m.m[2][1] = static_cast<float>(cy * sx);
    m.m[2][2] = static_cast<float>(cy * cx);
    m.m[2][3] = oz;
    return m;
}

// SteamVR 2.x official oculus_quest2_controller component_local transforms.
struct QuestTouchComponentOffsets {
    vr::HmdMatrix34_t raw;
    vr::HmdMatrix34_t tip;
    vr::HmdMatrix34_t openxrAim;
    vr::HmdMatrix34_t openxrGrip;
    vr::HmdMatrix34_t handgrip;
    vr::HmdMatrix34_t base;

    static QuestTouchComponentOffsets ForHand(bool isLeft) {
        const float s = isLeft ? 1.0f : -1.0f;
        QuestTouchComponentOffsets o{};
        o.raw = MakeIdentityMatrix34();
        o.tip = MakeLocalComponentMatrix34(s * 0.016694f, -0.02522f, 0.024687f, -37.4f, 0.0f, 0.0f);
        o.openxrAim = MakeLocalComponentMatrix34(s * 0.007f, -0.03894766f, 0.00949694f, -39.4f, 0.0f, 0.0f);
        o.openxrGrip = MakeLocalComponentMatrix34(s * 0.007f, -0.00182941f, 0.1019482f, 20.6f, 0.0f, 0.0f);
        o.handgrip = MakeLocalComponentMatrix34(0.0f, 0.003f, 0.097f, 5.037f, 0.0f, 0.0f);
        o.base = MakeLocalComponentMatrix34(-s * 0.0034f, -0.0034f, 0.1491f, -0.4f, 180.0f, 0.0f);
        return o;
    }
};

// Composes T_world_comp = T_world_root * T_local_comp including rigid-body linear & angular velocity.
vr::DriverPose_t ComposeComponentWorldPose(const vr::DriverPose_t& root, const vr::HmdMatrix34_t& local) {
    const double qw = root.qRotation.w;
    const double qx = root.qRotation.x;
    const double qy = root.qRotation.y;
    const double qz = root.qRotation.z;

    double rRoot[3][3] = {
        {1.0 - 2.0 * (qy * qy + qz * qz), 2.0 * (qx * qy - qw * qz),       2.0 * (qx * qz + qw * qy)},
        {2.0 * (qx * qy + qw * qz),       1.0 - 2.0 * (qx * qx + qz * qz), 2.0 * (qy * qz - qw * qx)},
        {2.0 * (qx * qz - qw * qy),       2.0 * (qy * qz + qw * qx),       1.0 - 2.0 * (qx * qx + qy * qy)},
    };

    const double lx = local.m[0][3];
    const double ly = local.m[1][3];
    const double lz = local.m[2][3];
    const double rOffset[3] = {
        rRoot[0][0] * lx + rRoot[0][1] * ly + rRoot[0][2] * lz,
        rRoot[1][0] * lx + rRoot[1][1] * ly + rRoot[1][2] * lz,
        rRoot[2][0] * lx + rRoot[2][1] * ly + rRoot[2][2] * lz,
    };

    // R_world_comp = R_root * R_local
    double rc[3][3]{};
    for (int i = 0; i < 3; ++i) {
        for (int j = 0; j < 3; ++j) {
            rc[i][j] = rRoot[i][0] * local.m[0][j] +
                       rRoot[i][1] * local.m[1][j] +
                       rRoot[i][2] * local.m[2][j];
        }
    }

    // Matrix -> quaternion
    double cw = 1.0, cx = 0.0, cy = 0.0, cz = 0.0;
    const double trace = rc[0][0] + rc[1][1] + rc[2][2];
    if (trace > 0.0) {
        const double s = std::sqrt(trace + 1.0) * 2.0;
        cw = 0.25 * s;
        cx = (rc[2][1] - rc[1][2]) / s;
        cy = (rc[0][2] - rc[2][0]) / s;
        cz = (rc[1][0] - rc[0][1]) / s;
    } else if (rc[0][0] > rc[1][1] && rc[0][0] > rc[2][2]) {
        const double s = std::sqrt(1.0 + rc[0][0] - rc[1][1] - rc[2][2]) * 2.0;
        cw = (rc[2][1] - rc[1][2]) / s;
        cx = 0.25 * s;
        cy = (rc[0][1] + rc[1][0]) / s;
        cz = (rc[0][2] + rc[2][0]) / s;
    } else if (rc[1][1] > rc[2][2]) {
        const double s = std::sqrt(1.0 + rc[1][1] - rc[0][0] - rc[2][2]) * 2.0;
        cw = (rc[0][2] - rc[2][0]) / s;
        cx = (rc[0][1] + rc[1][0]) / s;
        cy = 0.25 * s;
        cz = (rc[1][2] + rc[2][1]) / s;
    } else {
        const double s = std::sqrt(1.0 + rc[2][2] - rc[0][0] - rc[1][1]) * 2.0;
        cw = (rc[1][0] - rc[0][1]) / s;
        cx = (rc[0][2] + rc[2][0]) / s;
        cy = (rc[1][2] + rc[2][1]) / s;
        cz = 0.25 * s;
    }

    // Rigid body velocity at offset point: v_comp = v_root + omega_root x (R_root * p_local)
    const double wx = root.vecAngularVelocity[0];
    const double wy = root.vecAngularVelocity[1];
    const double wz = root.vecAngularVelocity[2];
    const double vx = root.vecVelocity[0] + (wy * rOffset[2] - wz * rOffset[1]);
    const double vy = root.vecVelocity[1] + (wz * rOffset[0] - wx * rOffset[2]);
    const double vz = root.vecVelocity[2] + (wx * rOffset[1] - wy * rOffset[0]);

    return MakePose(
        root.vecPosition[0] + rOffset[0],
        root.vecPosition[1] + rOffset[1],
        root.vecPosition[2] + rOffset[2],
        cx, cy, cz, cw,
        root.deviceIsConnected,
        vx, vy, vz,
        wx, wy, wz);
}

vr::HmdQuaternionf_t QuatNormalize(vr::HmdQuaternionf_t q) {
    const float len = std::sqrt(q.w * q.w + q.x * q.x + q.y * q.y + q.z * q.z);
    if (len > 1e-6f) {
        q.w /= len;
        q.x /= len;
        q.y /= len;
        q.z /= len;
    } else {
        q = {1.0f, 0.0f, 0.0f, 0.0f};
    }
    return q;
}

vr::HmdQuaternionf_t QuatFromEulerXYZ(float rx, float ry, float rz) {
    const float cx = std::cos(rx * 0.5f);
    const float sx = std::sin(rx * 0.5f);
    const float cy = std::cos(ry * 0.5f);
    const float sy = std::sin(ry * 0.5f);
    const float cz = std::cos(rz * 0.5f);
    const float sz = std::sin(rz * 0.5f);

    return QuatNormalize({
        cx * cy * cz + sx * sy * sz,
        sx * cy * cz - cx * sy * sz,
        cx * sy * cz + sx * cy * sz,
        cx * cy * sz - sx * sy * cz,
    });
}

vr::HmdQuaternionf_t QuatMul(const vr::HmdQuaternionf_t& a, const vr::HmdQuaternionf_t& b) {
    return QuatNormalize({
        a.w * b.w - a.x * b.x - a.y * b.y - a.z * b.z,
        a.w * b.x + a.x * b.w + a.y * b.z - a.z * b.y,
        a.w * b.y - a.x * b.z + a.y * b.w + a.z * b.x,
        a.w * b.z + a.x * b.y - a.y * b.x + a.z * b.w,
    });
}

vr::HmdQuaternionf_t QuatFromAxisZ(float rad) {
    return {std::cos(rad * 0.5f), 0.0f, 0.0f, std::sin(rad * 0.5f)};
}

void QuatRotateVec3(const vr::HmdQuaternionf_t& q, float vx, float vy, float vz,
                    float& ox, float& oy, float& oz) {
    const float tx = 2.0f * (q.y * vz - q.z * vy);
    const float ty = 2.0f * (q.z * vx - q.x * vz);
    const float tz = 2.0f * (q.x * vy - q.y * vx);
    ox = vx + q.w * tx + (q.y * tz - q.z * ty);
    oy = vy + q.w * ty + (q.z * tx - q.x * tz);
    oz = vz + q.w * tz + (q.x * ty - q.y * tx);
}

vr::VRBoneTransform_t MakeBoneQuat(float x, float y, float z, const vr::HmdQuaternionf_t& q) {
    vr::VRBoneTransform_t b{};
    b.position.v[0] = x;
    b.position.v[1] = y;
    b.position.v[2] = z;
    b.position.v[3] = 1.0f;
    b.orientation = QuatNormalize(q);
    return b;
}

vr::VRBoneTransform_t ComposeBone(const vr::VRBoneTransform_t& parent, const vr::VRBoneTransform_t& child) {
    float rx = 0.0f, ry = 0.0f, rz = 0.0f;
    QuatRotateVec3(parent.orientation,
                   child.position.v[0], child.position.v[1], child.position.v[2],
                   rx, ry, rz);
    return MakeBoneQuat(
        parent.position.v[0] + rx,
        parent.position.v[1] + ry,
        parent.position.v[2] + rz,
        QuatMul(parent.orientation, child.orientation));
}

// Builds an OpenVR 31-bone hand skeleton matching Valve's official vr_glove rest pose
// with flexion strictly along each phalanx's local +Z axis and exact FK aux bones.
void BuildHandSkeletonPose5(bool isLeft,
                            float thumbCurl,
                            float indexCurl,
                            float middleCurl,
                            float ringCurl,
                            float pinkyCurl,
                            vr::VRBoneTransform_t outBones[kSkeletonBoneCount]) {
    const float thCurl = std::clamp(thumbCurl, 0.0f, 1.0f);
    const float idxCurl = std::clamp(indexCurl, 0.0f, 1.0f);
    const float midCurl = std::clamp(middleCurl, 0.0f, 1.0f);
    const float rngCurl = std::clamp(ringCurl, 0.0f, 1.0f);
    const float pnkCurl = std::clamp(pinkyCurl, 0.0f, 1.0f);

    // 0: Root at /pose/raw
    outBones[0] = MakeBoneQuat(0.0f, 0.0f, 0.0f, {1.0f, 0.0f, 0.0f, 0.0f});

    // 1: Wrist aligns vr_glove (+Z fingers, -X left palm / +X right palm, +Y thumb)
    // onto Oculus Touch /pose/handgrip (-Z forward, +X left palm / -X right palm, +Y thumb, +5.037 deg pitch)
    constexpr float kWristHalfPitch = 0.5f * 5.037f * static_cast<float>(kDegToRad);
    const vr::HmdQuaternionf_t qWrist = {0.0f, 0.0f, std::cos(kWristHalfPitch), std::sin(kWristHalfPitch)};
    outBones[1] = MakeBoneQuat(0.0f, 0.003f, 0.097f, qWrist);

    const float boneSign = isLeft ? 1.0f : -1.0f;

    // 2..5: Thumb (exact vr_glove_left/right_model.glb rest poses + local +Z flexion)
    const vr::HmdQuaternionf_t qThumb0Rest = isLeft
        ? vr::HmdQuaternionf_t{0.276387f, 0.541194f, 0.182029f, 0.773036f}
        : vr::HmdQuaternionf_t{0.541194f, -0.276387f, 0.773036f, -0.182029f};
    const vr::HmdQuaternionf_t qThumb1Rest = {0.969173f, 0.000061f, -0.001372f, 0.246377f};
    const vr::HmdQuaternionf_t qThumb2Rest = {0.988173f, 0.000098f, 0.001403f, 0.153335f};

    outBones[2] = MakeBoneQuat(
        isLeft ? -0.017914f : 0.017914f, 0.029178f, 0.025298f,
        QuatMul(qThumb0Rest, QuatFromAxisZ(-0.18f + 0.55f * thCurl)));
    outBones[3] = MakeBoneQuat(
        boneSign * 0.040406f, 0.0f, 0.0f,
        QuatMul(qThumb1Rest, QuatFromAxisZ(-0.25f + 0.85f * thCurl)));
    outBones[4] = MakeBoneQuat(
        boneSign * 0.032517f, 0.0f, 0.0f,
        QuatMul(qThumb2Rest, QuatFromAxisZ(-0.18f + 0.80f * thCurl)));
    outBones[5] = MakeBoneQuat(boneSign * 0.030464f, 0.0f, 0.0f, {1.0f, 0.0f, 0.0f, 0.0f});

    struct GloveFingerSpec {
        int baseIndex;
        float metaX, metaY, metaZ;
        vr::HmdQuaternionf_t metaQL;
        vr::HmdQuaternionf_t metaQR;
        float lenMeta, lenProx, lenInter, lenDist;
        vr::HmdQuaternionf_t proxQ;
        vr::HmdQuaternionf_t interQ;
        vr::HmdQuaternionf_t distQ;
        float curl;
    };

    const GloveFingerSpec fingers[4] = {
        {6, -0.001557f, 0.021073f, 0.014787f,
         {0.550753f, 0.531056f, -0.351434f, 0.539578f},
         {0.531056f, -0.550753f, 0.539578f, 0.351434f},
         0.073798f, 0.043287f, 0.028275f, 0.022822f,
         {0.968981f, 0.001623f, -0.052887f, 0.241404f},
         {0.982770f, -0.000086f, 0.005041f, 0.184762f},
         {0.997072f, 0.000031f, -0.001166f, 0.076458f},
         idxCurl},
        {11, 0.002177f, 0.007120f, 0.016319f,
         {0.533423f, 0.561750f, -0.419737f, 0.472988f},
         {0.561750f, -0.533423f, 0.472988f, 0.419737f},
         0.070886f, 0.043109f, 0.033266f, 0.025892f,
         {0.973388f, 0.0f, -0.000185f, 0.229163f},
         {0.987529f, 0.000093f, -0.003688f, 0.157396f},
         {0.989962f, -0.000107f, 0.004125f, 0.141277f},
         midCurl},
        {16, 0.000513f, -0.006545f, 0.016348f,
         {0.516692f, 0.550143f, -0.495548f, 0.429888f},
         {0.550143f, -0.516692f, 0.429888f, 0.495548f},
         0.065975f, 0.040331f, 0.028489f, 0.022430f,
         {0.974556f, -0.000901f, -0.040957f, 0.220369f},
         {0.991001f, -0.000073f, 0.002531f, 0.133830f},
         {0.990788f, 0.000199f, -0.004263f, 0.135355f},
         rngCurl},
        {21, -0.002478f, -0.018981f, 0.015214f,
         {-0.485758f, -0.515327f, 0.615016f, -0.346746f},
         {0.515327f, -0.485758f, 0.346746f, 0.615016f},
         0.062856f, 0.029874f, 0.017979f, 0.018018f,
         {0.993491f, 0.003942f, 0.028164f, 0.110308f},
         {0.991114f, 0.000383f, -0.011456f, 0.132523f},
         {0.994006f, -0.000538f, 0.012702f, 0.108581f},
         pnkCurl},
    };

    for (const auto& f : fingers) {
        const float proxDelta = -0.35f + 1.45f * f.curl;
        const float interDelta = -0.25f + 1.50f * f.curl;
        const float distDelta = -0.22f + 1.20f * f.curl;

        outBones[f.baseIndex + 0] = MakeBoneQuat(
            isLeft ? f.metaX : -f.metaX, f.metaY, f.metaZ,
            isLeft ? f.metaQL : f.metaQR);
        outBones[f.baseIndex + 1] = MakeBoneQuat(
            boneSign * f.lenMeta, 0.0f, 0.0f,
            QuatMul(f.proxQ, QuatFromAxisZ(proxDelta)));
        outBones[f.baseIndex + 2] = MakeBoneQuat(
            boneSign * f.lenProx, 0.0f, 0.0f,
            QuatMul(f.interQ, QuatFromAxisZ(interDelta)));
        outBones[f.baseIndex + 3] = MakeBoneQuat(
            boneSign * f.lenInter, 0.0f, 0.0f,
            QuatMul(f.distQ, QuatFromAxisZ(distDelta)));
        outBones[f.baseIndex + 4] = MakeBoneQuat(
            boneSign * f.lenDist, 0.0f, 0.0f,
            {1.0f, 0.0f, 0.0f, 0.0f});
    }

    // 26..30: Aux bones in Root space via exact forward kinematics to each finger's distal joint
    const vr::VRBoneTransform_t wristRoot = outBones[1];
    outBones[26] = ComposeBone(ComposeBone(ComposeBone(wristRoot, outBones[2]), outBones[3]), outBones[4]);
    for (int fi = 0; fi < 4; ++fi) {
        const int b = 6 + fi * 5;
        vr::VRBoneTransform_t cur = ComposeBone(wristRoot, outBones[b + 0]);
        cur = ComposeBone(cur, outBones[b + 1]);
        cur = ComposeBone(cur, outBones[b + 2]);
        cur = ComposeBone(cur, outBones[b + 3]);
        outBones[27 + fi] = cur;
    }
}

// ============================================================================
// Global State, Shared Memory & Synchronization
// ============================================================================
std::mutex g_controlMutex; // Cold-path pipe & device activation only (never acquired by GetPose)
std::atomic<bool> g_running{false};
std::atomic<bool> g_driverActivated{false};
std::atomic<bool> g_dashboardActive{true};
std::atomic<uint32_t> g_sceneAppPid{0};
std::atomic<bool> g_inStandby{false};
std::atomic<uint32_t> g_lastUserActivitySeq{0};
std::atomic<int> g_wakePulseFrames{0};
DisplaySettings g_displaySettings{};
std::atomic<uint32_t> g_renderWidth{1920};
std::atomic<uint32_t> g_renderHeight{1080};
std::atomic<float> g_horizontalFovDeg{100.0f};
std::atomic<float> g_refreshRateHz{144.0f};

HANDLE g_shmHandle = nullptr;
MonocleShmRegion* g_shmRegion = nullptr;
std::atomic<uint64_t> g_hapticSeq{0};
std::atomic<uint64_t> g_lastAppliedShmSeq{0};

std::string GetShmName() {
    char envBuf[256] = {};
    const DWORD len = GetEnvironmentVariableA("MONOCLE_DRIVER_SHM", envBuf, sizeof(envBuf));
    if (len > 0 && len < sizeof(envBuf)) {
        return std::string(envBuf, len);
    }
    return "Local\\MonocleDriverState";
}

void PublishDisplayTelemetryToShm() {
    if (!g_shmRegion) return;
    const uint32_t eyeW = g_renderWidth.load(std::memory_order_relaxed);
    const uint32_t eyeH = g_renderHeight.load(std::memory_order_relaxed);
    const float hfov = g_horizontalFovDeg.load(std::memory_order_relaxed);
    const float hz = g_refreshRateHz.load(std::memory_order_relaxed);

    g_shmRegion->telemetry.eyeWidth = eyeW;
    g_shmRegion->telemetry.eyeHeight = eyeH;
    g_shmRegion->telemetry.textureWidth = eyeW * 2;
    g_shmRegion->telemetry.textureHeight = eyeH;
    g_shmRegion->telemetry.horizontalFovDeg = hfov;
    g_shmRegion->telemetry.refreshRateMilliHz = static_cast<uint32_t>(std::lround(static_cast<double>(hz) * 1000.0));
}

bool IsMonocleHostRunning() {
    char forceBuf[32] = {};
    const DWORD forceLen = GetEnvironmentVariableA(kForceDriverEnvVar, forceBuf, sizeof(forceBuf));
    if (forceLen > 0 && forceLen < sizeof(forceBuf) &&
        (std::strcmp(forceBuf, "1") == 0 || std::strcmp(forceBuf, "true") == 0)) {
        return true;
    }

    HANDLE hEvent = OpenEventA(SYNCHRONIZE, FALSE, kHostRunningEventName);
    if (hEvent != nullptr) {
        CloseHandle(hEvent);
        return true;
    }

    HANDLE hMutex = OpenMutexA(SYNCHRONIZE, FALSE, kHostRunningEventName);
    if (hMutex != nullptr) {
        CloseHandle(hMutex);
        return true;
    }

    return false;
}

void TouchDriverHeartbeat() {
    if (!g_shmRegion) return;
    __atomic_fetch_add(&g_shmRegion->telemetry.driverHeartbeatTick, 1ULL, __ATOMIC_RELEASE);
    __atomic_store_n(&g_shmRegion->telemetry.driverHeartbeatUs, SteadyNowUs(), __ATOMIC_RELEASE);
}

bool InitSharedMemory() {
    const std::string name = GetShmName();
    g_shmHandle = CreateFileMappingA(
        INVALID_HANDLE_VALUE,
        nullptr,
        PAGE_READWRITE,
        0,
        static_cast<DWORD>(sizeof(MonocleShmRegion)),
        name.c_str());
    if (!g_shmHandle) {
        DriverLog("driver_monocle: CreateFileMappingA(%s) failed err=%lu\n", name.c_str(), GetLastError());
        return false;
    }

    const bool alreadyExisted = (GetLastError() == ERROR_ALREADY_EXISTS);
    void* view = MapViewOfFile(g_shmHandle, FILE_MAP_ALL_ACCESS, 0, 0, sizeof(MonocleShmRegion));
    if (!view) {
        DriverLog("driver_monocle: MapViewOfFile(%s) failed err=%lu\n", name.c_str(), GetLastError());
        CloseHandle(g_shmHandle);
        g_shmHandle = nullptr;
        return false;
    }

    g_shmRegion = static_cast<MonocleShmRegion*>(view);
    if (!alreadyExisted ||
        g_shmRegion->header.magic != kShmMagic ||
        g_shmRegion->header.version != kShmVersion ||
        g_shmRegion->header.structSize != sizeof(MonocleShmRegion)) {
        std::memset(g_shmRegion, 0, sizeof(MonocleShmRegion));
        g_shmRegion->header.magic = kShmMagic;
        g_shmRegion->header.version = kShmVersion;
        g_shmRegion->header.structSize = sizeof(MonocleShmRegion);
    }

    g_shmRegion->header.driverPid = static_cast<uint64_t>(GetCurrentProcessId());
    g_shmRegion->telemetry.sharedTextureHandle = 0ULL;
    g_shmRegion->telemetry.hmdObjectId = vr::k_unTrackedDeviceIndexInvalid;
    g_shmRegion->telemetry.leftObjectId = vr::k_unTrackedDeviceIndexInvalid;
    g_shmRegion->telemetry.rightObjectId = vr::k_unTrackedDeviceIndexInvalid;
    g_shmRegion->telemetry.driverHeartbeatTick = 1ULL;
    g_shmRegion->telemetry.driverHeartbeatUs = SteadyNowUs();
    g_shmRegion->telemetry.driverFlags = kDriverFlagActive;
    g_hapticSeq.store(g_shmRegion->telemetry.hapticWriteIndex, std::memory_order_relaxed);
    PublishDisplayTelemetryToShm();
    std::atomic_thread_fence(std::memory_order_release);

    DriverLog("driver_monocle: Shared memory mapped at %s (%zu bytes)\n", name.c_str(), sizeof(MonocleShmRegion));
    return true;
}

void CleanupSharedMemory() {
    if (g_shmRegion) {
        __atomic_store_n(&g_shmRegion->telemetry.driverFlags, 0u, __ATOMIC_RELEASE);
        __atomic_store_n(&g_shmRegion->telemetry.sharedTextureHandle, 0ULL, __ATOMIC_RELEASE);
        __atomic_store_n(&g_shmRegion->header.driverPid, 0ULL, __ATOMIC_RELEASE);
        std::atomic_thread_fence(std::memory_order_release);
        UnmapViewOfFile(g_shmRegion);
        g_shmRegion = nullptr;
    }
    if (g_shmHandle) {
        CloseHandle(g_shmHandle);
        g_shmHandle = nullptr;
    }
}

bool TryReadShmHostBlock(ShmHostBlock& outCopy, uint64_t& outSeq) {
    if (!g_shmRegion) return false;
    for (int attempt = 0; attempt < 8; ++attempt) {
        const uint64_t s1 = __atomic_load_n(&g_shmRegion->host.seqLock, __ATOMIC_ACQUIRE);
        if (s1 == 0ULL) {
            return false;
        }
        if ((s1 & 1ULL) != 0ULL) {
            YieldProcessor();
            continue;
        }
        std::memcpy(&outCopy, &g_shmRegion->host, sizeof(ShmHostBlock));
        std::atomic_thread_fence(std::memory_order_acquire);
        const uint64_t s2 = __atomic_load_n(&g_shmRegion->host.seqLock, __ATOMIC_ACQUIRE);
        if (s1 == s2) {
            outSeq = s1;
            return true;
        }
    }
    return false;
}

void PushHapticEventToShm(uint32_t hand, float durationSec, float frequencyHz, float amplitude) {
    if (!g_shmRegion) return;
    const uint64_t seq = g_hapticSeq.fetch_add(1, std::memory_order_relaxed) + 1ULL;
    const uint32_t slotIndex = static_cast<uint32_t>((seq - 1ULL) & kHapticRingMask);
    ShmHapticEvent& slot = g_shmRegion->haptics[slotIndex];
    slot.timestampUs = SteadyNowUs();
    slot.hand = hand;
    slot.durationSec = durationSec;
    slot.frequencyHz = frequencyHz;
    slot.amplitude = amplitude;
    std::atomic_thread_fence(std::memory_order_release);
    __atomic_store_n(&slot.sequence, seq, __ATOMIC_RELEASE);
    __atomic_store_n(&g_shmRegion->telemetry.hapticWriteIndex, seq, __ATOMIC_RELEASE);
}

void LoadDisplaySettings() {
    DisplaySettings cfg{};

    if (auto* settings = vr::VRSettings()) {
        const char* sections[2] = {"monocle", "driver_monocle"};
        for (const char* section : sections) {
            vr::EVRSettingsError err = vr::VRSettingsError_None;
            int32_t w = settings->GetInt32(section, "renderWidth", &err);
            if (err != vr::VRSettingsError_None) {
                err = vr::VRSettingsError_None;
                w = settings->GetInt32(section, "displayWidth", &err);
            }
            if (err == vr::VRSettingsError_None && w >= static_cast<int32_t>(kMinDisplayWidth) && w <= static_cast<int32_t>(kMaxDisplayWidth)) {
                cfg.renderWidth = static_cast<uint32_t>(w);
            }

            err = vr::VRSettingsError_None;
            int32_t h = settings->GetInt32(section, "renderHeight", &err);
            if (err != vr::VRSettingsError_None) {
                err = vr::VRSettingsError_None;
                h = settings->GetInt32(section, "displayHeight", &err);
            }
            if (err == vr::VRSettingsError_None && h >= static_cast<int32_t>(kMinDisplayHeight) && h <= static_cast<int32_t>(kMaxDisplayHeight)) {
                cfg.renderHeight = static_cast<uint32_t>(h);
            }

            err = vr::VRSettingsError_None;
            const float fov = settings->GetFloat(section, "horizontalFovDeg", &err);
            if (err == vr::VRSettingsError_None && fov >= 60.0f && fov <= 130.0f) {
                cfg.horizontalFovDeg = fov;
            }

            err = vr::VRSettingsError_None;
            const float hz = settings->GetFloat(section, "refreshRate", &err);
            if (err == vr::VRSettingsError_None && hz >= kMinRefreshHz && hz <= kMaxRefreshHz) {
                cfg.refreshRate = hz;
            }
        }
    }

    char envBuf[64] = {};
    if (GetEnvironmentVariableA("MONOCLE_RENDER_WIDTH", envBuf, sizeof(envBuf)) > 0 ||
        GetEnvironmentVariableA("MONOCLE_DISPLAY_WIDTH", envBuf, sizeof(envBuf)) > 0) {
        const long v = std::strtol(envBuf, nullptr, 10);
        if (v >= static_cast<long>(kMinDisplayWidth) && v <= static_cast<long>(kMaxDisplayWidth)) {
            cfg.renderWidth = static_cast<uint32_t>(v);
        }
    }
    if (GetEnvironmentVariableA("MONOCLE_RENDER_HEIGHT", envBuf, sizeof(envBuf)) > 0 ||
        GetEnvironmentVariableA("MONOCLE_DISPLAY_HEIGHT", envBuf, sizeof(envBuf)) > 0) {
        const long v = std::strtol(envBuf, nullptr, 10);
        if (v >= static_cast<long>(kMinDisplayHeight) && v <= static_cast<long>(kMaxDisplayHeight)) {
            cfg.renderHeight = static_cast<uint32_t>(v);
        }
    }
    if (GetEnvironmentVariableA("MONOCLE_HFOV_DEG", envBuf, sizeof(envBuf)) > 0) {
        const float v = std::strtof(envBuf, nullptr);
        if (v >= 60.0f && v <= 130.0f) cfg.horizontalFovDeg = v;
    }
    if (GetEnvironmentVariableA("MONOCLE_REFRESH_RATE", envBuf, sizeof(envBuf)) > 0 ||
        GetEnvironmentVariableA("MONOCLE_DISPLAY_HZ", envBuf, sizeof(envBuf)) > 0) {
        const float v = std::strtof(envBuf, nullptr);
        if (v >= kMinRefreshHz && v <= kMaxRefreshHz) cfg.refreshRate = v;
    }

    if (g_shmRegion) {
        const uint32_t shmW = __atomic_load_n(&g_shmRegion->header.desiredDisplayWidth, __ATOMIC_ACQUIRE);
        const uint32_t shmH = __atomic_load_n(&g_shmRegion->header.desiredDisplayHeight, __ATOMIC_ACQUIRE);
        const uint32_t shmMilliHz = __atomic_load_n(&g_shmRegion->header.desiredRefreshRateMilliHz, __ATOMIC_ACQUIRE);
        if (shmW >= kMinDisplayWidth && shmW <= kMaxDisplayWidth) {
            cfg.renderWidth = shmW;
        }
        if (shmH >= kMinDisplayHeight && shmH <= kMaxDisplayHeight) {
            cfg.renderHeight = shmH;
        }
        if (shmMilliHz > 0u) {
            const float shmHz = static_cast<float>(shmMilliHz) / 1000.0f;
            if (shmHz >= kMinRefreshHz && shmHz <= kMaxRefreshHz) {
                cfg.refreshRate = shmHz;
            }
        }
    }

    g_displaySettings = cfg;
    g_renderWidth.store(cfg.renderWidth, std::memory_order_relaxed);
    g_renderHeight.store(cfg.renderHeight, std::memory_order_relaxed);
    g_horizontalFovDeg.store(cfg.horizontalFovDeg, std::memory_order_relaxed);
    g_refreshRateHz.store(cfg.refreshRate, std::memory_order_relaxed);
    PublishDisplayTelemetryToShm();

    DriverLog("driver_monocle: display %ux%u (aspect=%.4f) hfov=%.1fdeg %.1fHz\n",
              cfg.renderWidth, cfg.renderHeight, cfg.AspectRatio(), cfg.horizontalFovDeg, cfg.refreshRate);
}

// ============================================================================
// HMD Display Component & High-Precision Drift-Free Virtual Display
// ============================================================================
struct MonocleDisplayComponent {
    const DisplayComponentVTable* vtbl;
};

struct MonocleVirtualDisplay {
    const VirtualDisplayVTable* vtbl;
    std::atomic<int64_t> lastVsyncNs{0};
    int64_t nextVsyncNs = 0;
    std::atomic<uint64_t> presentFrameCount{0};
    std::atomic<uint64_t> vsyncFrameCount{0};
    std::atomic<uint64_t> lastBackbufferHandle{0};
    HANDLE presentEvent = nullptr;
    HANDLE waitableTimer = nullptr;

    ~MonocleVirtualDisplay() {
        if (waitableTimer) {
            CloseHandle(waitableTimer);
            waitableTimer = nullptr;
        }
        if (presentEvent) {
            CloseHandle(presentEvent);
            presentEvent = nullptr;
        }
    }
};

void Display_GetWindowBounds(void*, int32_t* pnX, int32_t* pnY, uint32_t* pnWidth, uint32_t* pnHeight) {
    if (pnX) *pnX = 0;
    if (pnY) *pnY = 0;
    if (pnWidth) *pnWidth = g_renderWidth.load(std::memory_order_relaxed) * 2;
    if (pnHeight) *pnHeight = g_renderHeight.load(std::memory_order_relaxed);
}

bool Display_IsDisplayOnDesktop(void*) { return false; }
bool Display_IsDisplayRealDisplay(void*) { return false; }

void Display_GetRecommendedRenderTargetSize(void*, uint32_t* pnWidth, uint32_t* pnHeight) {
    if (pnWidth) *pnWidth = g_renderWidth.load(std::memory_order_relaxed);
    if (pnHeight) *pnHeight = g_renderHeight.load(std::memory_order_relaxed);
}

void Display_GetEyeOutputViewport(void*, vr::EVREye eEye, uint32_t* pnX, uint32_t* pnY, uint32_t* pnWidth, uint32_t* pnHeight) {
    const uint32_t w = g_renderWidth.load(std::memory_order_relaxed);
    const uint32_t h = g_renderHeight.load(std::memory_order_relaxed);
    if (pnY) *pnY = 0;
    if (pnWidth) *pnWidth = w;
    if (pnHeight) *pnHeight = h;
    if (pnX) *pnX = (eEye == vr::Eye_Left) ? 0 : w;
}

void Display_GetProjectionRaw(void*, vr::EVREye, float* pfLeft, float* pfRight, float* pfTop, float* pfBottom) {
    DisplaySettings s{};
    s.renderWidth = g_renderWidth.load(std::memory_order_relaxed);
    s.renderHeight = g_renderHeight.load(std::memory_order_relaxed);
    s.horizontalFovDeg = g_horizontalFovDeg.load(std::memory_order_relaxed);
    const float tanHalfH = s.TanHalfHorizontal();
    const float tanHalfV = s.TanHalfVertical();
    if (pfLeft) *pfLeft = -tanHalfH;
    if (pfRight) *pfRight = tanHalfH;
    if (pfTop) *pfTop = -tanHalfV;
    if (pfBottom) *pfBottom = tanHalfV;
}

vr::DistortionCoordinates_t* Display_ComputeDistortion(void*, vr::DistortionCoordinates_t* out, vr::EVREye, float fU, float fV) {
    out->rfRed[0] = fU;
    out->rfRed[1] = fV;
    out->rfGreen[0] = fU;
    out->rfGreen[1] = fV;
    out->rfBlue[0] = fU;
    out->rfBlue[1] = fV;
    return out;
}

bool Display_ComputeInverseDistortion(void*, vr::HmdVector2_t* pResult, vr::EVREye, uint32_t, float fU, float fV) {
    if (pResult) {
        pResult->v[0] = fU;
        pResult->v[1] = fV;
    }
    return true;
}

const DisplayComponentVTable g_displayVTable = {
    Display_GetWindowBounds,
    Display_IsDisplayOnDesktop,
    Display_IsDisplayRealDisplay,
    Display_GetRecommendedRenderTargetSize,
    Display_GetEyeOutputViewport,
    Display_GetProjectionRaw,
    Display_ComputeDistortion,
    Display_ComputeInverseDistortion,
};

void VirtualDisplay_Present(void* self, const vr::PresentInfo_t* pPresentInfo, uint32_t) {
    auto* vd = static_cast<MonocleVirtualDisplay*>(self);
    uint64_t handle = vd->lastBackbufferHandle.load(std::memory_order_relaxed);
    if (pPresentInfo) {
        handle = pPresentInfo->backbufferTextureHandle;
        vd->lastBackbufferHandle.store(handle, std::memory_order_relaxed);
    }
    const uint64_t count = vd->presentFrameCount.fetch_add(1, std::memory_order_relaxed) + 1ULL;

    if (g_shmRegion) {
        __atomic_store_n(&g_shmRegion->telemetry.sharedTextureHandle, handle, __ATOMIC_RELEASE);
        __atomic_store_n(&g_shmRegion->telemetry.presentFrameCount, count, __ATOMIC_RELEASE);
        TouchDriverHeartbeat();
    }
    if (vd->presentEvent) {
        SetEvent(vd->presentEvent);
    }
}

void VirtualDisplay_WaitForPresent(void* self) {
    auto* vd = static_cast<MonocleVirtualDisplay*>(self);
    const double refreshHz = std::clamp(
        static_cast<double>(g_refreshRateHz.load(std::memory_order_relaxed)),
        static_cast<double>(kMinRefreshHz),
        static_cast<double>(kMaxRefreshHz));
    const int64_t frameIntervalNs = static_cast<int64_t>(std::llround(1e9 / refreshHz));

    int64_t nowNs = SteadyNowNs();
    if (vd->nextVsyncNs == 0 || nowNs > vd->nextVsyncNs + 2 * frameIntervalNs) {
        vd->nextVsyncNs = nowNs + frameIntervalNs;
    } else {
        vd->nextVsyncNs += frameIntervalNs;
    }

    while (nowNs < vd->nextVsyncNs) {
        const int64_t remainingNs = vd->nextVsyncNs - nowNs;
        if (vd->waitableTimer && remainingNs > 400000) {
            // Wake ~200us before deadline via high-resolution waitable timer, then finish with short yield.
            LARGE_INTEGER dueTime{};
            dueTime.QuadPart = -((remainingNs - 200000) / 100);
            if (dueTime.QuadPart < 0 && SetWaitableTimer(vd->waitableTimer, &dueTime, 0, nullptr, nullptr, FALSE)) {
                WaitForSingleObject(vd->waitableTimer, 50);
            }
        } else if (!vd->waitableTimer && remainingNs > 1500000) {
            Sleep(1);
        } else {
            YieldProcessor();
        }
        nowNs = SteadyNowNs();
    }

    vd->lastVsyncNs.store(nowNs, std::memory_order_release);
    const uint64_t vsyncCount = vd->vsyncFrameCount.fetch_add(1, std::memory_order_relaxed) + 1ULL;
    if (g_shmRegion) {
        __atomic_store_n(&g_shmRegion->telemetry.vsyncFrameCount, vsyncCount, __ATOMIC_RELEASE);
    }
}

bool VirtualDisplay_GetTimeSinceLastVsync(void* self, float* pfSecondsSinceLastVsync, uint64_t* pulFrameCounter) {
    auto* vd = static_cast<MonocleVirtualDisplay*>(self);
    const int64_t lastNs = vd->lastVsyncNs.load(std::memory_order_acquire);
    const int64_t nowNs = SteadyNowNs();
    const int64_t elapsedNs = (lastNs > 0 && nowNs > lastNs) ? (nowNs - lastNs) : 0;
    if (pfSecondsSinceLastVsync) {
        *pfSecondsSinceLastVsync = static_cast<float>(static_cast<double>(elapsedNs) * 1e-9);
    }
    if (pulFrameCounter) {
        const uint64_t vsyncs = vd->vsyncFrameCount.load(std::memory_order_relaxed);
        *pulFrameCounter = vsyncs > 0 ? vsyncs : vd->presentFrameCount.load(std::memory_order_relaxed);
    }
    return true;
}

const VirtualDisplayVTable g_virtualDisplayVTable = {
    VirtualDisplay_Present,
    VirtualDisplay_WaitForPresent,
    VirtualDisplay_GetTimeSinceLastVsync,
};

// ============================================================================
// HMD Device (monocle_hmd)
// ============================================================================
struct MonocleHmdDevice {
    const TrackedDeviceVTable* vtbl;
    std::atomic<uint32_t> objectId{vr::k_unTrackedDeviceIndexInvalid};
    vr::PropertyContainerHandle_t propContainer = vr::k_ulInvalidPropertyContainer;
    vr::VRInputComponentHandle_t proximityHandle = vr::k_ulInvalidInputComponentHandle;
    std::atomic<bool> proximityActive{true};
    LockFreePoseSlot poseSlot{};
    MonocleDisplayComponent display{&g_displayVTable};
    MonocleVirtualDisplay virtualDisplay{&g_virtualDisplayVTable};
};

std::string ResolveDriverChaperonePath() {
    HMODULE hMod = nullptr;
    if (!GetModuleHandleExA(
            GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS | GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
            reinterpret_cast<LPCSTR>(&ResolveDriverChaperonePath),
            &hMod) || !hMod) {
        return {};
    }
    char pathBuf[MAX_PATH]{};
    const DWORD len = GetModuleFileNameA(hMod, pathBuf, MAX_PATH);
    if (len == 0 || len >= MAX_PATH) {
        return {};
    }
    std::string p(pathBuf, len);
    // Strip \bin\win64\driver_monocle.dll (3 path components) to reach driver root.
    for (int i = 0; i < 3; ++i) {
        const size_t slash = p.find_last_of("\\/");
        if (slash == std::string::npos) {
            return {};
        }
        p.erase(slash);
    }
    p += "\\resources\\chaperone_info.vrchap";
    return p;
}

void UpdateDashboardTelemetryFlags() {
    if (!g_shmRegion) return;
    const bool dash = g_dashboardActive.load(std::memory_order_relaxed);
    const bool hasScene = g_sceneAppPid.load(std::memory_order_relaxed) != 0u;
    uint32_t flags = __atomic_load_n(&g_shmRegion->telemetry.driverFlags, __ATOMIC_RELAXED);
    flags &= ~(kDriverFlagDashboardActive | kDriverFlagSceneAppActive | kDriverFlagDashboardOrHomeActive);
    if (dash) {
        flags |= kDriverFlagDashboardActive | kDriverFlagDashboardOrHomeActive;
    }
    if (hasScene) flags |= kDriverFlagSceneAppActive;
    __atomic_store_n(&g_shmRegion->telemetry.driverFlags, flags, __ATOMIC_RELEASE);
}

vr::EVRInitError Hmd_Activate(void* self, uint32_t unObjectId) {
    auto* hmd = static_cast<MonocleHmdDevice*>(self);
    std::lock_guard<std::mutex> lock(g_controlMutex);
    hmd->objectId.store(unObjectId, std::memory_order_release);
    hmd->propContainer = vr::VRProperties()->TrackedDeviceToPropertyContainer(unObjectId);

    const float hz = g_refreshRateHz.load(std::memory_order_relaxed);
    auto* props = vr::VRProperties();
    props->SetStringProperty(hmd->propContainer, vr::Prop_TrackingSystemName_String, "monocle");
    props->SetStringProperty(hmd->propContainer, vr::Prop_ModelNumber_String, "Monocle Virtual HMD");
    props->SetStringProperty(hmd->propContainer, vr::Prop_SerialNumber_String, "monocle_hmd");
    props->SetStringProperty(hmd->propContainer, vr::Prop_ManufacturerName_String, "K Lab");
    props->SetStringProperty(hmd->propContainer, vr::Prop_RenderModelName_String, "generic_hmd");
    props->SetStringProperty(hmd->propContainer, vr::Prop_ControllerType_String, "rift");
    props->SetStringProperty(hmd->propContainer, vr::Prop_InputProfilePath_String, "{monocle}/input/monocle_hmd_profile.json");
    props->SetFloatProperty(hmd->propContainer, vr::Prop_UserIpdMeters_Float, 0.064f);
    props->SetFloatProperty(hmd->propContainer, vr::Prop_UserHeadToEyeDepthMeters_Float, 0.0f);
    props->SetFloatProperty(hmd->propContainer, vr::Prop_DisplayFrequency_Float, hz);
    props->SetFloatProperty(hmd->propContainer, vr::Prop_SecondsFromVsyncToPhotons_Float, 1.0f / hz);
    props->SetUint64Property(hmd->propContainer, vr::Prop_CurrentUniverseId_Uint64, kUniverseId);
    props->SetBoolProperty(hmd->propContainer, vr::Prop_IsOnDesktop_Bool, false);
    props->SetBoolProperty(hmd->propContainer, vr::Prop_DisplayDebugMode_Bool, false);
    props->SetBoolProperty(hmd->propContainer, vr::Prop_ContainsProximitySensor_Bool, true);
    const std::string chapPath = ResolveDriverChaperonePath();
    if (!chapPath.empty()) {
        props->SetStringProperty(hmd->propContainer, vr::Prop_DriverProvidedChaperonePath_String, chapPath.c_str());
    }
    props->SetBoolProperty(hmd->propContainer, vr::Prop_DriverProvidedChaperoneVisibility_Bool, false);

    hmd->proximityHandle = vr::k_ulInvalidInputComponentHandle;
    hmd->proximityActive.store(true, std::memory_order_relaxed);
    auto proxErr = vr::VRDriverInput()->CreateBooleanComponent(hmd->propContainer, "/proximity", &hmd->proximityHandle);
    if (proxErr == vr::VRInputError_None) {
        vr::VRDriverInput()->UpdateBooleanComponent(hmd->proximityHandle, true, 0.0);
    } else {
        DriverLog("driver_monocle: CreateBooleanComponent(/proximity) err=%d\n", static_cast<int>(proxErr));
    }

    const vr::DriverPose_t initialPose = hmd->poseSlot.Load();
    vr::VRServerDriverHost()->TrackedDevicePoseUpdated(unObjectId, initialPose, sizeof(vr::DriverPose_t));

    if (g_shmRegion) {
        g_shmRegion->telemetry.hmdObjectId = unObjectId;
        g_shmRegion->telemetry.driverFlags |= kDriverFlagHmdConnected;
        UpdateDashboardTelemetryFlags();
    }

    DriverLog("driver_monocle: HMD monocle_hmd activated (id=%u, %ux%u %.1fHz)\n",
              unObjectId,
              g_renderWidth.load(std::memory_order_relaxed),
              g_renderHeight.load(std::memory_order_relaxed),
              hz);
    return vr::VRInitError_None;
}

void Hmd_Deactivate(void* self) {
    auto* hmd = static_cast<MonocleHmdDevice*>(self);
    std::lock_guard<std::mutex> lock(g_controlMutex);
    hmd->objectId.store(vr::k_unTrackedDeviceIndexInvalid, std::memory_order_release);
    hmd->propContainer = vr::k_ulInvalidPropertyContainer;
    hmd->proximityHandle = vr::k_ulInvalidInputComponentHandle;
    if (g_shmRegion) {
        g_shmRegion->telemetry.hmdObjectId = vr::k_unTrackedDeviceIndexInvalid;
        g_shmRegion->telemetry.driverFlags &= ~kDriverFlagHmdConnected;
    }
}

void Hmd_EnterStandby(void*) {
    g_inStandby.store(true, std::memory_order_release);
}

void* Hmd_GetComponent(void* self, const char* pchComponentNameAndVersion) {
    auto* hmd = static_cast<MonocleHmdDevice*>(self);
    if (!pchComponentNameAndVersion) return nullptr;
    if (std::strcmp(pchComponentNameAndVersion, vr::IVRDisplayComponent_Version) == 0) {
        return &hmd->display;
    }
    if (std::strcmp(pchComponentNameAndVersion, vr::IVRVirtualDisplay_Version) == 0) {
        return &hmd->virtualDisplay;
    }
    return nullptr;
}

void Hmd_DebugRequest(void*, const char*, char* pchResponseBuffer, uint32_t unResponseBufferSize) {
    if (pchResponseBuffer && unResponseBufferSize > 0) {
        pchResponseBuffer[0] = '\0';
    }
}

// Lock-free hot path: never contends with control mutex; reads freshest SHM frame directly when ahead of RunFrame.
vr::DriverPose_t* Hmd_GetPose(void* self, vr::DriverPose_t* out) {
    auto* hmd = static_cast<MonocleHmdDevice*>(self);
    if (g_shmRegion) {
        const uint64_t latest = __atomic_load_n(&g_shmRegion->host.seqLock, __ATOMIC_ACQUIRE);
        if (latest > g_lastAppliedShmSeq.load(std::memory_order_acquire)) {
            ShmHostBlock copy{};
            uint64_t seq = 0;
            if (TryReadShmHostBlock(copy, seq)) {
                *out = PoseFromShm(copy.hmd);
                return out;
            }
        }
    }
    *out = hmd->poseSlot.Load();
    return out;
}

const TrackedDeviceVTable g_hmdVTable = {
    Hmd_Activate,
    Hmd_Deactivate,
    Hmd_EnterStandby,
    Hmd_GetComponent,
    Hmd_DebugRequest,
    Hmd_GetPose,
};

// ============================================================================
// Dual Touch Skeletal Controller Device
// ============================================================================
struct MonocleControllerDevice {
    const TrackedDeviceVTable* vtbl;
    bool isLeft = true;
    const char* serial = "";
    std::atomic<uint32_t> objectId{vr::k_unTrackedDeviceIndexInvalid};
    vr::PropertyContainerHandle_t propContainer = vr::k_ulInvalidPropertyContainer;
    LockFreePoseSlot poseSlot{};
    QuestTouchComponentOffsets componentOffsets{};
    std::unordered_map<std::string, vr::VRInputComponentHandle_t> boolInputs;
    std::unordered_map<std::string, vr::VRInputComponentHandle_t> scalarInputs;
    std::unordered_map<std::string, vr::VRInputComponentHandle_t> poseInputs;
    vr::VRInputComponentHandle_t hapticHandle = vr::k_ulInvalidInputComponentHandle;
    vr::VRInputComponentHandle_t skeletonHandle = vr::k_ulInvalidInputComponentHandle;

    float triggerValue = 0.0f;
    float gripValue = 0.0f;
    float joyX = 0.0f;
    float joyY = 0.0f;
    float fingerCurls[5] = {0.0f, 0.0f, 0.0f, 0.0f, 0.0f};
    bool hasExplicitCurls = false;
    bool thumbEngaged = false;

    void CreateBool(const char* path) {
        vr::VRInputComponentHandle_t handle = vr::k_ulInvalidInputComponentHandle;
        const auto err = vr::VRDriverInput()->CreateBooleanComponent(propContainer, path, &handle);
        if (err == vr::VRInputError_None) {
            boolInputs[path] = handle;
            vr::VRDriverInput()->UpdateBooleanComponent(handle, false, 0.0);
        } else {
            DriverLog("driver_monocle: CreateBooleanComponent(%s) err=%d\n", path, static_cast<int>(err));
        }
    }

    void CreateScalar(const char* path, vr::EVRScalarType type, vr::EVRScalarUnits units) {
        vr::VRInputComponentHandle_t handle = vr::k_ulInvalidInputComponentHandle;
        const auto err = vr::VRDriverInput()->CreateScalarComponent(propContainer, path, &handle, type, units);
        if (err == vr::VRInputError_None) {
            scalarInputs[path] = handle;
            vr::VRDriverInput()->UpdateScalarComponent(handle, 0.0f, 0.0);
        } else {
            DriverLog("driver_monocle: CreateScalarComponent(%s) err=%d\n", path, static_cast<int>(err));
        }
    }

    void CreatePoseComp(const char* path, const vr::HmdMatrix34_t& localOffset) {
        vr::VRInputComponentHandle_t handle = vr::k_ulInvalidInputComponentHandle;
        const auto err = vr::VRDriverInput()->CreatePoseComponent(propContainer, path, &handle);
        if (err == vr::VRInputError_None) {
            poseInputs[path] = handle;
            vr::VRDriverInput()->UpdatePoseComponent(handle, &localOffset, 0.0);
        } else {
            DriverLog("driver_monocle: CreatePoseComponent(%s) err=%d\n", path, static_cast<int>(err));
        }
    }

    void PushComponentOffsets() {
        if (!vr::VRDriverInput()) return;
        auto pushOne = [&](const char* path, const vr::HmdMatrix34_t& mat) {
            auto it = poseInputs.find(path);
            if (it != poseInputs.end()) {
                vr::VRDriverInput()->UpdatePoseComponent(it->second, &mat, 0.0);
            }
        };
        pushOne("/pose/raw", componentOffsets.raw);
        pushOne("/pose/tip", componentOffsets.tip);
        pushOne("/pose/openxr_aim", componentOffsets.openxrAim);
        pushOne("/pose/openxr_grip", componentOffsets.openxrGrip);
        pushOne("/pose/handgrip", componentOffsets.handgrip);
        pushOne("/pose/base", componentOffsets.base);
    }

    void UpdateSkeleton() {
        if (skeletonHandle == vr::k_ulInvalidInputComponentHandle || !vr::VRDriverInput()) {
            return;
        }
        float th, idx, mid, rng, pnk;
        if (hasExplicitCurls) {
            th = std::clamp(fingerCurls[0], 0.0f, 1.0f);
            idx = std::clamp(fingerCurls[1], 0.0f, 1.0f);
            mid = std::clamp(fingerCurls[2], 0.0f, 1.0f);
            rng = std::clamp(fingerCurls[3], 0.0f, 1.0f);
            pnk = std::clamp(fingerCurls[4], 0.0f, 1.0f);
        } else {
            th = std::max({triggerValue * 0.35f, gripValue * 0.50f, thumbEngaged ? 0.65f : 0.0f});
            idx = triggerValue;
            mid = gripValue;
            rng = gripValue;
            pnk = gripValue;
        }

        vr::VRBoneTransform_t withCtrl[kSkeletonBoneCount];
        vr::VRBoneTransform_t withoutCtrl[kSkeletonBoneCount];
        BuildHandSkeletonPose5(isLeft, th, idx, mid, rng, pnk, withCtrl);
        BuildHandSkeletonPose5(isLeft,
                               th,
                               std::min(1.0f, idx * 1.15f),
                               std::min(1.0f, mid * 1.15f),
                               std::min(1.0f, rng * 1.15f),
                               std::min(1.0f, pnk * 1.15f),
                               withoutCtrl);
        vr::VRDriverInput()->UpdateSkeletonComponent(
            skeletonHandle, vr::VRSkeletalMotionRange_WithController, withCtrl, kSkeletonBoneCount);
        vr::VRDriverInput()->UpdateSkeletonComponent(
            skeletonHandle, vr::VRSkeletalMotionRange_WithoutController, withoutCtrl, kSkeletonBoneCount);
    }

    void UpdateBoolIfPresent(const char* path, bool value) {
        auto it = boolInputs.find(path);
        if (it != boolInputs.end()) {
            vr::VRDriverInput()->UpdateBooleanComponent(it->second, value, 0.0);
        }
    }

    void UpdateScalarIfPresent(const char* path, float value) {
        auto it = scalarInputs.find(path);
        if (it != scalarInputs.end()) {
            vr::VRDriverInput()->UpdateScalarComponent(it->second, value, 0.0);
        }
    }

    void ApplyShmInput(const ShmControllerInput& in) {
        if (objectId.load(std::memory_order_acquire) == vr::k_unTrackedDeviceIndexInvalid || !vr::VRDriverInput()) {
            return;
        }
        const float cTrig = std::clamp(in.trigger, 0.0f, 1.0f);
        const float cGrip = std::clamp(in.grip, 0.0f, 1.0f);
        const float cJx = std::clamp(in.joystickX, -1.0f, 1.0f);
        const float cJy = std::clamp(in.joystickY, -1.0f, 1.0f);
        const uint32_t m = in.buttonsMask;

        triggerValue = cTrig;
        gripValue = cGrip;
        joyX = cJx;
        joyY = cJy;

        const bool sysClick = (m & kBtnSystemClick) != 0u;
        const bool menuClick = (m & kBtnMenuClick) != 0u;
        const bool priClick = (m & kBtnPrimaryClick) != 0u;
        const bool secClick = (m & kBtnSecondaryClick) != 0u;
        const bool joyClick = (m & kBtnJoystickClick) != 0u;
        const bool thumbRest = (m & kBtnThumbRestTouch) != 0u;
        const bool trigClick = ((m & kBtnTriggerClick) != 0u) || (cTrig >= 0.75f);
        const bool trigTouch = ((m & kBtnTriggerTouch) != 0u) || (cTrig > 0.05f) || trigClick;
        const bool gripClick = ((m & kBtnGripClick) != 0u) || (cGrip >= 0.75f);
        const bool gripTouch = ((m & kBtnGripTouch) != 0u) || (cGrip > 0.05f) || gripClick;
        const bool priTouch = ((m & kBtnPrimaryTouch) != 0u) || priClick;
        const bool secTouch = ((m & kBtnSecondaryTouch) != 0u) || secClick;
        const bool joyTouch = ((m & kBtnJoystickTouch) != 0u) || joyClick || (std::fabs(cJx) > 0.01f || std::fabs(cJy) > 0.01f);

        thumbEngaged = joyTouch || priTouch || secTouch || thumbRest || sysClick || menuClick;
        hasExplicitCurls = (m & kBtnExplicitFingerCurls) != 0u;
        for (int i = 0; i < 5; ++i) {
            fingerCurls[i] = std::clamp(in.fingerCurls[i], 0.0f, 1.0f);
        }

        UpdateScalarIfPresent("/input/trigger/value", cTrig);
        UpdateBoolIfPresent("/input/trigger/touch", trigTouch);
        UpdateBoolIfPresent("/input/trigger/click", trigClick);

        UpdateScalarIfPresent("/input/grip/value", cGrip);
        UpdateBoolIfPresent("/input/grip/touch", gripTouch);
        UpdateBoolIfPresent("/input/grip/click", gripClick);

        UpdateScalarIfPresent("/input/joystick/x", cJx);
        UpdateScalarIfPresent("/input/joystick/y", cJy);
        UpdateBoolIfPresent("/input/joystick/touch", joyTouch);
        UpdateBoolIfPresent("/input/joystick/click", joyClick);

        UpdateBoolIfPresent("/input/thumbrest/touch", thumbRest);
        if (isLeft) {
            // Left small menu button (F1) and System button both drive /input/system so SteamVR Dashboard toggles reliably.
            const bool leftSysClick = sysClick || menuClick;
            UpdateBoolIfPresent("/input/system/click", leftSysClick);
            UpdateBoolIfPresent("/input/system/touch", leftSysClick);
        } else {
            // Right small menu button (F2) drives /input/application_menu per standard oculus_touch profile.
            const bool rightMenuClick = menuClick || sysClick;
            UpdateBoolIfPresent("/input/application_menu/click", rightMenuClick);
            UpdateBoolIfPresent("/input/application_menu/touch", rightMenuClick);
        }

        if (isLeft) {
            UpdateBoolIfPresent("/input/x/click", priClick);
            UpdateBoolIfPresent("/input/x/touch", priTouch);
            UpdateBoolIfPresent("/input/y/click", secClick);
            UpdateBoolIfPresent("/input/y/touch", secTouch);
        } else {
            UpdateBoolIfPresent("/input/a/click", priClick);
            UpdateBoolIfPresent("/input/a/touch", priTouch);
            UpdateBoolIfPresent("/input/b/click", secClick);
            UpdateBoolIfPresent("/input/b/touch", secTouch);
        }

        UpdateSkeleton();
    }

    bool SetBoolLocked(const std::string& path, bool value) {
        bool handled = false;
        auto it = boolInputs.find(path);
        if (it != boolInputs.end()) {
            vr::VRDriverInput()->UpdateBooleanComponent(it->second, value, 0.0);
            handled = true;
        }

        if (path == "/input/grip/click" || path == "/input/squeeze/click") {
            UpdateBoolIfPresent("/input/grip/click", value);
            UpdateBoolIfPresent("/input/grip/touch", value);
            UpdateBoolIfPresent("/input/squeeze/click", value);
            UpdateBoolIfPresent("/input/squeeze/touch", value);
            gripValue = value ? 1.0f : 0.0f;
            hasExplicitCurls = false;
            UpdateScalarIfPresent("/input/grip/value", gripValue);
            UpdateScalarIfPresent("/input/squeeze/value", gripValue);
            UpdateSkeleton();
            return true;
        }
        if (path == "/input/trigger/click") {
            UpdateBoolIfPresent("/input/trigger/touch", value);
            triggerValue = value ? 1.0f : 0.0f;
            hasExplicitCurls = false;
            UpdateScalarIfPresent("/input/trigger/value", triggerValue);
            UpdateSkeleton();
            return true;
        }
        if (path == "/input/a/click" || path == "/input/b/click" ||
            path == "/input/x/click" || path == "/input/y/click" ||
            path == "/input/system/click" || path == "/input/menu/click" ||
            path == "/input/application_menu/click" ||
            path == "/input/joystick/click") {
            const std::string touchPath = path.substr(0, path.size() - 5) + "touch";
            UpdateBoolIfPresent(touchPath.c_str(), value);
            thumbEngaged = value || (std::fabs(joyX) > 0.05f || std::fabs(joyY) > 0.05f);
            UpdateSkeleton();
        }
        return handled;
    }

    bool SetScalarLocked(const std::string& path, float value) {
        const float clampedOne = std::clamp(value, 0.0f, 1.0f);
        const float clampedTwo = std::clamp(value, -1.0f, 1.0f);

        if (path == "/input/grip/value" || path == "/input/squeeze/value") {
            gripValue = clampedOne;
            hasExplicitCurls = false;
            UpdateScalarIfPresent("/input/grip/value", clampedOne);
            UpdateScalarIfPresent("/input/squeeze/value", clampedOne);
            UpdateBoolIfPresent("/input/grip/touch", clampedOne > 0.05f);
            UpdateBoolIfPresent("/input/grip/click", clampedOne >= 0.75f);
            UpdateBoolIfPresent("/input/squeeze/touch", clampedOne > 0.05f);
            UpdateBoolIfPresent("/input/squeeze/click", clampedOne >= 0.75f);
            UpdateSkeleton();
            return true;
        }

        if (path == "/input/trigger/value") {
            triggerValue = clampedOne;
            hasExplicitCurls = false;
            UpdateScalarIfPresent("/input/trigger/value", clampedOne);
            UpdateBoolIfPresent("/input/trigger/touch", clampedOne > 0.05f);
            UpdateBoolIfPresent("/input/trigger/click", clampedOne >= 0.75f);
            UpdateSkeleton();
            return true;
        }

        if (path == "/input/joystick/x" || path == "/input/joystick/y") {
            if (path == "/input/joystick/x") {
                joyX = clampedTwo;
                UpdateScalarIfPresent("/input/joystick/x", clampedTwo);
            } else {
                joyY = clampedTwo;
                UpdateScalarIfPresent("/input/joystick/y", clampedTwo);
            }
            const bool touched = (std::fabs(joyX) > 0.05f || std::fabs(joyY) > 0.05f);
            thumbEngaged = touched;
            UpdateBoolIfPresent("/input/joystick/touch", touched);
            UpdateSkeleton();
            return true;
        }

        auto it = scalarInputs.find(path);
        if (it == scalarInputs.end()) return false;
        vr::VRDriverInput()->UpdateScalarComponent(it->second, value, 0.0);
        return true;
    }

    void ApplyFrameInputsLocked(float trig, float grip, float jx, float jy) {
        ShmControllerInput in{};
        in.trigger = trig;
        in.grip = grip;
        in.joystickX = jx;
        in.joystickY = jy;
        ApplyShmInput(in);
    }

    void ResetInputsLocked() {
        triggerValue = 0.0f;
        gripValue = 0.0f;
        joyX = 0.0f;
        joyY = 0.0f;
        hasExplicitCurls = false;
        thumbEngaged = false;
        for (float& c : fingerCurls) c = 0.0f;
        for (const auto& kv : boolInputs) {
            vr::VRDriverInput()->UpdateBooleanComponent(kv.second, false, 0.0);
        }
        for (const auto& kv : scalarInputs) {
            vr::VRDriverInput()->UpdateScalarComponent(kv.second, 0.0f, 0.0);
        }
        UpdateSkeleton();
    }
};

vr::EVRInitError Controller_Activate(void* self, uint32_t unObjectId) {
    auto* ctrl = static_cast<MonocleControllerDevice*>(self);
    std::lock_guard<std::mutex> lock(g_controlMutex);
    ctrl->objectId.store(unObjectId, std::memory_order_release);
    ctrl->propContainer = vr::VRProperties()->TrackedDeviceToPropertyContainer(unObjectId);
    ctrl->componentOffsets = QuestTouchComponentOffsets::ForHand(ctrl->isLeft);

    auto* props = vr::VRProperties();
    props->SetStringProperty(ctrl->propContainer, vr::Prop_TrackingSystemName_String, "oculus");
    props->SetStringProperty(ctrl->propContainer, vr::Prop_ManufacturerName_String, "K Lab");
    props->SetStringProperty(ctrl->propContainer, vr::Prop_SerialNumber_String, ctrl->serial);
    props->SetStringProperty(ctrl->propContainer, vr::Prop_ModelNumber_String,
                             ctrl->isLeft ? "Monocle Touch (Left)" : "Monocle Touch (Right)");
    props->SetStringProperty(ctrl->propContainer, vr::Prop_RenderModelName_String,
                             ctrl->isLeft ? "oculus_quest2_controller_left" : "oculus_quest2_controller_right");
    props->SetStringProperty(ctrl->propContainer, vr::Prop_RegisteredDeviceType_String,
                             ctrl->isLeft ? "oculus/monocle_controller_left" : "oculus/monocle_controller_right");
    props->SetStringProperty(ctrl->propContainer, vr::Prop_ControllerType_String, "oculus_touch");
    props->SetStringProperty(ctrl->propContainer, vr::Prop_InputProfilePath_String, "{monocle}/input/monocle_touch_profile.json");
    props->SetInt32Property(ctrl->propContainer, vr::Prop_ControllerRoleHint_Int32,
                            ctrl->isLeft ? vr::TrackedControllerRole_LeftHand : vr::TrackedControllerRole_RightHand);
    props->SetUint64Property(ctrl->propContainer, vr::Prop_CurrentUniverseId_Uint64, kUniverseId);
    props->SetBoolProperty(ctrl->propContainer, vr::Prop_Identifiable_Bool, true);
    props->SetBoolProperty(ctrl->propContainer, vr::Prop_NeverTracked_Bool, false);

    ctrl->boolInputs.clear();
    ctrl->scalarInputs.clear();
    ctrl->poseInputs.clear();

    ctrl->CreateScalar("/input/trigger/value", vr::VRScalarType_Absolute, vr::VRScalarUnits_NormalizedOneSided);
    ctrl->CreateScalar("/input/grip/value", vr::VRScalarType_Absolute, vr::VRScalarUnits_NormalizedOneSided);
    ctrl->CreateScalar("/input/joystick/x", vr::VRScalarType_Absolute, vr::VRScalarUnits_NormalizedTwoSided);
    ctrl->CreateScalar("/input/joystick/y", vr::VRScalarType_Absolute, vr::VRScalarUnits_NormalizedTwoSided);

    ctrl->CreateBool("/input/trigger/click");
    ctrl->CreateBool("/input/trigger/touch");
    ctrl->CreateBool("/input/grip/click");
    ctrl->CreateBool("/input/grip/touch");
    ctrl->CreateBool("/input/joystick/click");
    ctrl->CreateBool("/input/joystick/touch");
    ctrl->CreateBool("/input/thumbrest/touch");
    if (ctrl->isLeft) {
        ctrl->CreateBool("/input/system/click");
        ctrl->CreateBool("/input/system/touch");
    } else {
        ctrl->CreateBool("/input/application_menu/click");
        ctrl->CreateBool("/input/application_menu/touch");
    }

    if (ctrl->isLeft) {
        ctrl->CreateBool("/input/x/click");
        ctrl->CreateBool("/input/x/touch");
        ctrl->CreateBool("/input/y/click");
        ctrl->CreateBool("/input/y/touch");
    } else {
        ctrl->CreateBool("/input/a/click");
        ctrl->CreateBool("/input/a/touch");
        ctrl->CreateBool("/input/b/click");
        ctrl->CreateBool("/input/b/touch");
    }

    vr::VRDriverInput()->CreateHapticComponent(ctrl->propContainer, "/output/haptic", &ctrl->hapticHandle);

    // Register sub-pose components using exact SteamVR 2.x oculus_quest2_controller component_local matrices
    // so /pose/tip (-37.4 deg) and /pose/openxr_aim (-39.4 deg) match the 3D render model with zero angular offset.
    ctrl->CreatePoseComp("/pose/raw", ctrl->componentOffsets.raw);
    ctrl->CreatePoseComp("/pose/tip", ctrl->componentOffsets.tip);
    ctrl->CreatePoseComp("/pose/openxr_aim", ctrl->componentOffsets.openxrAim);
    ctrl->CreatePoseComp("/pose/openxr_grip", ctrl->componentOffsets.openxrGrip);
    ctrl->CreatePoseComp("/pose/handgrip", ctrl->componentOffsets.handgrip);
    ctrl->CreatePoseComp("/pose/base", ctrl->componentOffsets.base);

    // 31-bone OpenVR hand skeleton component
    vr::VRBoneTransform_t gripLimit[kSkeletonBoneCount];
    BuildHandSkeletonPose5(ctrl->isLeft, 0.6f, 0.9f, 0.9f, 0.9f, 0.9f, gripLimit);
    ctrl->skeletonHandle = vr::k_ulInvalidInputComponentHandle;
    const auto skelErr = vr::VRDriverInput()->CreateSkeletonComponent(
        ctrl->propContainer,
        ctrl->isLeft ? "/input/skeleton/left" : "/input/skeleton/right",
        ctrl->isLeft ? "/skeleton/hand/left" : "/skeleton/hand/right",
        "/pose/raw",
        vr::VRSkeletalTracking_Estimated,
        gripLimit,
        kSkeletonBoneCount,
        &ctrl->skeletonHandle);
    if (skelErr == vr::VRInputError_None) {
        ctrl->UpdateSkeleton();
    } else {
        DriverLog("driver_monocle: CreateSkeletonComponent(%s) err=%d\n",
                  ctrl->isLeft ? "left" : "right", static_cast<int>(skelErr));
    }

    const vr::DriverPose_t initialPose = ctrl->poseSlot.Load();
    vr::VRServerDriverHost()->TrackedDevicePoseUpdated(unObjectId, initialPose, sizeof(vr::DriverPose_t));

    if (g_shmRegion) {
        if (ctrl->isLeft) {
            g_shmRegion->telemetry.leftObjectId = unObjectId;
            g_shmRegion->telemetry.driverFlags |= kDriverFlagLeftConnected;
        } else {
            g_shmRegion->telemetry.rightObjectId = unObjectId;
            g_shmRegion->telemetry.driverFlags |= kDriverFlagRightConnected;
        }
    }

    DriverLog("driver_monocle: %s controller activated (id=%u, skeleton=%llu)\n",
              ctrl->isLeft ? "Left" : "Right", unObjectId,
              static_cast<unsigned long long>(ctrl->skeletonHandle));
    return vr::VRInitError_None;
}

void Controller_Deactivate(void* self) {
    auto* ctrl = static_cast<MonocleControllerDevice*>(self);
    std::lock_guard<std::mutex> lock(g_controlMutex);
    ctrl->objectId.store(vr::k_unTrackedDeviceIndexInvalid, std::memory_order_release);
    ctrl->propContainer = vr::k_ulInvalidPropertyContainer;
    ctrl->skeletonHandle = vr::k_ulInvalidInputComponentHandle;
    ctrl->hapticHandle = vr::k_ulInvalidInputComponentHandle;
    if (g_shmRegion) {
        if (ctrl->isLeft) {
            g_shmRegion->telemetry.leftObjectId = vr::k_unTrackedDeviceIndexInvalid;
            g_shmRegion->telemetry.driverFlags &= ~kDriverFlagLeftConnected;
        } else {
            g_shmRegion->telemetry.rightObjectId = vr::k_unTrackedDeviceIndexInvalid;
            g_shmRegion->telemetry.driverFlags &= ~kDriverFlagRightConnected;
        }
    }
}

void Controller_EnterStandby(void*) {}
void* Controller_GetComponent(void*, const char*) { return nullptr; }

void Controller_DebugRequest(void*, const char*, char* pchResponseBuffer, uint32_t unResponseBufferSize) {
    if (pchResponseBuffer && unResponseBufferSize > 0) {
        pchResponseBuffer[0] = '\0';
    }
}

// Lock-free hot path: never acquires g_controlMutex; reads freshest SHM frame directly when ahead of RunFrame.
vr::DriverPose_t* Controller_GetPose(void* self, vr::DriverPose_t* out) {
    auto* ctrl = static_cast<MonocleControllerDevice*>(self);
    if (g_shmRegion) {
        const uint64_t latest = __atomic_load_n(&g_shmRegion->host.seqLock, __ATOMIC_ACQUIRE);
        if (latest > g_lastAppliedShmSeq.load(std::memory_order_acquire)) {
            ShmHostBlock copy{};
            uint64_t seq = 0;
            if (TryReadShmHostBlock(copy, seq)) {
                *out = PoseFromShm(ctrl->isLeft ? copy.leftHand : copy.rightHand);
                return out;
            }
        }
    }
    *out = ctrl->poseSlot.Load();
    return out;
}

const TrackedDeviceVTable g_controllerVTable = {
    Controller_Activate,
    Controller_Deactivate,
    Controller_EnterStandby,
    Controller_GetComponent,
    Controller_DebugRequest,
    Controller_GetPose,
};

// ============================================================================
// Device Instances
// ============================================================================
MonocleHmdDevice g_hmd{&g_hmdVTable};
MonocleControllerDevice g_left{&g_controllerVTable, true, "monocle_controller_left"};
MonocleControllerDevice g_right{&g_controllerVTable, false, "monocle_controller_right"};

void PushPoseToSteamVr(uint32_t objectId, const vr::DriverPose_t& pose) {
    if (objectId != vr::k_unTrackedDeviceIndexInvalid && vr::VRServerDriverHost()) {
        vr::VRServerDriverHost()->TrackedDevicePoseUpdated(objectId, pose, sizeof(vr::DriverPose_t));
    }
}

void ResetAllStateLocked() {
    const vr::HmdQuaternionf_t hangQ = QuatFromEulerXYZ(-73.0f * static_cast<float>(kDegToRad), 0.0f, 0.0f);
    const vr::DriverPose_t hmdPose = MakePose(0.0, 1.65, 0.0, 0.0, 0.0, 0.0, 1.0, true);
    const vr::DriverPose_t leftPose = MakePose(-0.22, 1.15, -0.10, hangQ.x, hangQ.y, hangQ.z, hangQ.w, true);
    const vr::DriverPose_t rightPose = MakePose(0.22, 1.15, -0.10, hangQ.x, hangQ.y, hangQ.z, hangQ.w, true);

    g_hmd.poseSlot.Store(hmdPose);
    g_left.poseSlot.Store(leftPose);
    g_right.poseSlot.Store(rightPose);

    g_left.ResetInputsLocked();
    g_right.ResetInputsLocked();

    PushPoseToSteamVr(g_hmd.objectId.load(std::memory_order_acquire), hmdPose);
    PushPoseToSteamVr(g_left.objectId.load(std::memory_order_acquire), leftPose);
    PushPoseToSteamVr(g_right.objectId.load(std::memory_order_acquire), rightPose);
}

// ============================================================================
// Cold-Path Named Pipe Control Server (\\.\pipe\monocle-driver or MONOCLE_DRIVER_PIPE)
// ============================================================================
std::string GetPipeName() {
    char envBuf[256] = {};
    const DWORD len = GetEnvironmentVariableA("MONOCLE_DRIVER_PIPE", envBuf, sizeof(envBuf));
    if (len > 0 && len < sizeof(envBuf)) {
        std::string s(envBuf, len);
        if (s.rfind("\\\\.\\pipe\\", 0) == 0) {
            return s;
        }
        return std::string("\\\\.\\pipe\\") + s;
    }
    return "\\\\.\\pipe\\monocle-driver";
}

std::string ToUpper(std::string s) {
    for (char& c : s) {
        if (c >= 'a' && c <= 'z') c = static_cast<char>(c - 'a' + 'A');
    }
    return s;
}

std::string ToLower(std::string s) {
    for (char& c : s) {
        if (c >= 'A' && c <= 'Z') c = static_cast<char>(c - 'A' + 'a');
    }
    return s;
}

std::string FormatPresentLine(const char* prefix) {
    const uint32_t eyeW = g_renderWidth.load(std::memory_order_relaxed);
    const uint32_t eyeH = g_renderHeight.load(std::memory_order_relaxed);
    const float hfov = g_horizontalFovDeg.load(std::memory_order_relaxed);
    char buf[256];
    snprintf(buf, sizeof(buf),
             "%s handle=%llu frames=%llu vsyncs=%llu width=%u height=%u eye_width=%u eye_height=%u hfov=%.3f\n",
             prefix,
             static_cast<unsigned long long>(g_hmd.virtualDisplay.lastBackbufferHandle.load(std::memory_order_relaxed)),
             static_cast<unsigned long long>(g_hmd.virtualDisplay.presentFrameCount.load(std::memory_order_relaxed)),
             static_cast<unsigned long long>(g_hmd.virtualDisplay.vsyncFrameCount.load(std::memory_order_relaxed)),
             eyeW * 2,
             eyeH,
             eyeW,
             eyeH,
             hfov);
    return std::string(buf);
}

std::string HandleCommand(const std::string& rawLine, std::atomic<bool>& clientSubscribed) {
    std::string line = rawLine;
    while (!line.empty() && (line.back() == '\r' || line.back() == '\n' || line.back() == ' ' || line.back() == '\t')) {
        line.pop_back();
    }
    if (line.empty()) return "";

    std::istringstream iss(line);
    std::string cmd;
    iss >> cmd;
    cmd = ToUpper(cmd);

    if (cmd == "PING") {
        return "PONG\n";
    }

    if (cmd == "PRESENT_HANDLE") {
        return FormatPresentLine("OK");
    }

    if (cmd == "SUBSCRIBE_PRESENT") {
        int enable = 1;
        iss >> enable;
        clientSubscribed.store(enable != 0, std::memory_order_relaxed);
        return "OK\n";
    }

    if (cmd == "STATUS") {
        const vr::DriverPose_t hp = g_hmd.poseSlot.Load();
        const vr::DriverPose_t lp = g_left.poseSlot.Load();
        const vr::DriverPose_t rp = g_right.poseSlot.Load();
        char buf[384];
        snprintf(buf, sizeof(buf),
                 "OK hmd=%u:%d left=%u:%d right=%u:%d width=%u height=%u hfov=%.3f hz=%.2f shm=%d\n",
                 g_hmd.objectId.load(std::memory_order_acquire), hp.deviceIsConnected ? 1 : 0,
                 g_left.objectId.load(std::memory_order_acquire), lp.deviceIsConnected ? 1 : 0,
                 g_right.objectId.load(std::memory_order_acquire), rp.deviceIsConnected ? 1 : 0,
                 g_renderWidth.load(std::memory_order_relaxed),
                 g_renderHeight.load(std::memory_order_relaxed),
                 g_horizontalFovDeg.load(std::memory_order_relaxed),
                 g_refreshRateHz.load(std::memory_order_relaxed),
                 g_shmRegion ? 1 : 0);
        return buf;
    }

    if (cmd == "SET_DISPLAY") {
        uint32_t w = 0, h = 0;
        float hfov = 0.0f, hz = 0.0f;
        if (!(iss >> w >> h >> hfov >> hz)) {
            return "ERR usage: SET_DISPLAY <width> <height> <hfovDeg> <refreshHz>\n";
        }
        w = std::clamp<uint32_t>(w, kMinDisplayWidth, kMaxDisplayWidth);
        h = std::clamp<uint32_t>(h, kMinDisplayHeight, kMaxDisplayHeight);
        hfov = std::clamp(hfov, 60.0f, 130.0f);
        hz = std::clamp(hz, kMinRefreshHz, kMaxRefreshHz);

        std::lock_guard<std::mutex> lock(g_controlMutex);
        g_displaySettings.renderWidth = w;
        g_displaySettings.renderHeight = h;
        g_displaySettings.horizontalFovDeg = hfov;
        g_displaySettings.refreshRate = hz;
        g_renderWidth.store(w, std::memory_order_relaxed);
        g_renderHeight.store(h, std::memory_order_relaxed);
        g_horizontalFovDeg.store(hfov, std::memory_order_relaxed);
        g_refreshRateHz.store(hz, std::memory_order_relaxed);

        if (g_hmd.propContainer != vr::k_ulInvalidPropertyContainer && vr::VRProperties()) {
            vr::VRProperties()->SetFloatProperty(g_hmd.propContainer, vr::Prop_DisplayFrequency_Float, hz);
            vr::VRProperties()->SetFloatProperty(g_hmd.propContainer, vr::Prop_SecondsFromVsyncToPhotons_Float, 1.0f / hz);
        }
        PublishDisplayTelemetryToShm();
        return "OK\n";
    }

    if (cmd == "RESET") {
        std::lock_guard<std::mutex> lock(g_controlMutex);
        ResetAllStateLocked();
        return "OK\n";
    }

    if (cmd == "CONNECT") {
        std::string target;
        int conn = 1;
        if (!(iss >> target >> conn)) {
            return "ERR usage: CONNECT <hmd|left|right> <0|1>\n";
        }
        target = ToLower(target);
        const bool connected = (conn != 0);

        auto applyConn = [&](LockFreePoseSlot& slot, uint32_t id) {
            vr::DriverPose_t p = slot.Load();
            p.deviceIsConnected = connected;
            p.poseIsValid = connected;
            p.result = connected ? vr::TrackingResult_Running_OK : vr::TrackingResult_Uninitialized;
            slot.Store(p);
            PushPoseToSteamVr(id, p);
        };
        if (target == "hmd") {
            applyConn(g_hmd.poseSlot, g_hmd.objectId.load(std::memory_order_acquire));
            return "OK\n";
        }
        if (target == "left") {
            applyConn(g_left.poseSlot, g_left.objectId.load(std::memory_order_acquire));
            return "OK\n";
        }
        if (target == "right") {
            applyConn(g_right.poseSlot, g_right.objectId.load(std::memory_order_acquire));
            return "OK\n";
        }
        return "ERR unknown target\n";
    }

    // Legacy compatibility fallback commands (SHM is the primary hot path).
    if (cmd == "FRAME") {
        double hp[7], lp[7], rp[7];
        float lt = 0, lg = 0, ljx = 0, ljy = 0, rt = 0, rg = 0, rjx = 0, rjy = 0;
        for (double& v : hp) { if (!(iss >> v)) return "ERR usage: FRAME <hmd 7> <left 7> <right 7> <lt lg ljx ljy rt rg rjx rjy>\n"; }
        for (double& v : lp) { if (!(iss >> v)) return "ERR usage: FRAME <hmd 7> <left 7> <right 7> <lt lg ljx ljy rt rg rjx rjy>\n"; }
        for (double& v : rp) { if (!(iss >> v)) return "ERR usage: FRAME <hmd 7> <left 7> <right 7> <lt lg ljx ljy rt rg rjx rjy>\n"; }
        if (!(iss >> lt >> lg >> ljx >> ljy >> rt >> rg >> rjx >> rjy)) {
            return "ERR usage: FRAME <hmd 7> <left 7> <right 7> <lt lg ljx ljy rt rg rjx rjy>\n";
        }

        const vr::DriverPose_t hPose = MakePose(hp[0], hp[1], hp[2], hp[3], hp[4], hp[5], hp[6], g_hmd.poseSlot.Load().deviceIsConnected);
        const vr::DriverPose_t lPose = MakePose(lp[0], lp[1], lp[2], lp[3], lp[4], lp[5], lp[6], g_left.poseSlot.Load().deviceIsConnected);
        const vr::DriverPose_t rPose = MakePose(rp[0], rp[1], rp[2], rp[3], rp[4], rp[5], rp[6], g_right.poseSlot.Load().deviceIsConnected);

        g_hmd.poseSlot.Store(hPose);
        g_left.poseSlot.Store(lPose);
        g_right.poseSlot.Store(rPose);

        {
            std::lock_guard<std::mutex> lock(g_controlMutex);
            g_left.ApplyFrameInputsLocked(lt, lg, ljx, ljy);
            g_right.ApplyFrameInputsLocked(rt, rg, rjx, rjy);
        }

        PushPoseToSteamVr(g_hmd.objectId.load(std::memory_order_acquire), hPose);
        PushPoseToSteamVr(g_left.objectId.load(std::memory_order_acquire), lPose);
        PushPoseToSteamVr(g_right.objectId.load(std::memory_order_acquire), rPose);
        return FormatPresentLine("OK");
    }

    if (cmd == "POSE") {
        std::string target;
        double px = 0, py = 0, pz = 0, qx = 0, qy = 0, qz = 0, qw = 1;
        if (!(iss >> target >> px >> py >> pz >> qx >> qy >> qz >> qw)) {
            return "ERR usage: POSE <hmd|left|right> <px> <py> <pz> <qx> <qy> <qz> <qw> [connected=1|0]\n";
        }
        bool connected = true;
        std::string connTok;
        if (iss >> connTok) {
            if (connTok == "0" || connTok == "connected=0" || ToLower(connTok) == "false") {
                connected = false;
            }
        }
        target = ToLower(target);
        const vr::DriverPose_t pose = MakePose(px, py, pz, qx, qy, qz, qw, connected);
        if (target == "hmd") {
            g_hmd.poseSlot.Store(pose);
            PushPoseToSteamVr(g_hmd.objectId.load(std::memory_order_acquire), pose);
            return "OK\n";
        }
        if (target == "left") {
            g_left.poseSlot.Store(pose);
            PushPoseToSteamVr(g_left.objectId.load(std::memory_order_acquire), pose);
            return "OK\n";
        }
        if (target == "right") {
            g_right.poseSlot.Store(pose);
            PushPoseToSteamVr(g_right.objectId.load(std::memory_order_acquire), pose);
            return "OK\n";
        }
        return "ERR unknown target\n";
    }

    if (cmd == "BOOL") {
        std::string target, comp;
        int val = 0;
        if (!(iss >> target >> comp >> val)) {
            return "ERR usage: BOOL <hmd|left|right> <component_path> <0|1>\n";
        }
        target = ToLower(target);
        std::lock_guard<std::mutex> lock(g_controlMutex);
        if (target == "hmd") {
            if ((comp == "/proximity" || comp == "/input/proximity") &&
                g_hmd.proximityHandle != vr::k_ulInvalidInputComponentHandle) {
                g_hmd.proximityActive.store(val != 0, std::memory_order_relaxed);
                vr::VRDriverInput()->UpdateBooleanComponent(g_hmd.proximityHandle, val != 0, 0.0);
                return "OK\n";
            }
            return "ERR unknown hmd bool component: " + comp + "\n";
        }
        MonocleControllerDevice* ctrl = (target == "left") ? &g_left : (target == "right" ? &g_right : nullptr);
        if (!ctrl) return "ERR unknown target\n";
        if (ctrl->objectId.load(std::memory_order_acquire) == vr::k_unTrackedDeviceIndexInvalid) {
            return "ERR controller not activated\n";
        }
        if (!ctrl->SetBoolLocked(comp, val != 0)) {
            return "ERR unknown bool component: " + comp + "\n";
        }
        return "OK\n";
    }

    if (cmd == "SCALAR") {
        std::string hand, comp;
        float val = 0.0f;
        if (!(iss >> hand >> comp >> val)) {
            return "ERR usage: SCALAR <left|right> <component_path> <float>\n";
        }
        hand = ToLower(hand);
        std::lock_guard<std::mutex> lock(g_controlMutex);
        MonocleControllerDevice* ctrl = (hand == "left") ? &g_left : (hand == "right" ? &g_right : nullptr);
        if (!ctrl) return "ERR unknown hand\n";
        if (ctrl->objectId.load(std::memory_order_acquire) == vr::k_unTrackedDeviceIndexInvalid) {
            return "ERR controller not activated\n";
        }
        if (!ctrl->SetScalarLocked(comp, val)) {
            return "ERR unknown scalar component: " + comp + "\n";
        }
        return "OK\n";
    }

    return "ERR unknown command: " + cmd + "\n";
}

void ServePipeClient(HANDLE pipe) {
    std::mutex writeMutex;
    std::atomic<bool> clientAlive{true};
    std::atomic<bool> subscribed{false};

    std::thread pusher([&]() {
        uint64_t lastSentHandle = 0;
        uint64_t lastSentFrame = 0;
        while (g_running.load(std::memory_order_relaxed) && clientAlive.load(std::memory_order_relaxed)) {
            if (g_hmd.virtualDisplay.presentEvent) {
                WaitForSingleObject(g_hmd.virtualDisplay.presentEvent, 25);
            } else {
                Sleep(16);
            }
            if (!subscribed.load(std::memory_order_relaxed) || !clientAlive.load(std::memory_order_relaxed)) {
                continue;
            }
            const uint64_t h = g_hmd.virtualDisplay.lastBackbufferHandle.load(std::memory_order_relaxed);
            const uint64_t f = g_hmd.virtualDisplay.presentFrameCount.load(std::memory_order_relaxed);
            if (h != lastSentHandle || f != lastSentFrame) {
                lastSentHandle = h;
                lastSentFrame = f;
                const std::string ev = FormatPresentLine("EVENT PRESENT");
                std::lock_guard<std::mutex> lk(writeMutex);
                DWORD written = 0;
                if (!WriteFile(pipe, ev.data(), static_cast<DWORD>(ev.size()), &written, nullptr)) {
                    clientAlive.store(false, std::memory_order_relaxed);
                    break;
                }
            }
        }
    });

    std::string pending;
    char buf[2048];
    while (g_running.load(std::memory_order_relaxed) && clientAlive.load(std::memory_order_relaxed)) {
        DWORD bytesRead = 0;
        const BOOL ok = ReadFile(pipe, buf, sizeof(buf), &bytesRead, nullptr);
        if (!ok || bytesRead == 0) {
            break;
        }
        pending.append(buf, bytesRead);
        size_t pos = 0;
        while ((pos = pending.find('\n')) != std::string::npos) {
            const std::string line = pending.substr(0, pos);
            pending.erase(0, pos + 1);
            const std::string resp = HandleCommand(line, subscribed);
            if (!resp.empty()) {
                std::lock_guard<std::mutex> lk(writeMutex);
                DWORD bytesWritten = 0;
                if (!WriteFile(pipe, resp.data(), static_cast<DWORD>(resp.size()), &bytesWritten, nullptr)) {
                    clientAlive.store(false, std::memory_order_relaxed);
                    break;
                }
            }
        }
    }

    clientAlive.store(false, std::memory_order_relaxed);
    if (g_hmd.virtualDisplay.presentEvent) {
        SetEvent(g_hmd.virtualDisplay.presentEvent);
    }
    if (pusher.joinable()) {
        pusher.join();
    }

    FlushFileBuffers(pipe);
    DisconnectNamedPipe(pipe);
    CloseHandle(pipe);
}

std::thread g_pipeThread;
std::string g_pipeName;

void PipeServerLoop() {
    DriverLog("driver_monocle: Named pipe server listening on %s\n", g_pipeName.c_str());
    while (g_running.load(std::memory_order_relaxed)) {
        HANDLE pipe = CreateNamedPipeA(
            g_pipeName.c_str(),
            PIPE_ACCESS_DUPLEX,
            PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT,
            PIPE_UNLIMITED_INSTANCES,
            8192,
            8192,
            0,
            nullptr);
        if (pipe == INVALID_HANDLE_VALUE) {
            DriverLog("driver_monocle: CreateNamedPipeA failed err=%lu\n", GetLastError());
            Sleep(100);
            continue;
        }
        const BOOL connected = ConnectNamedPipe(pipe, nullptr) ? TRUE : (GetLastError() == ERROR_PIPE_CONNECTED);
        if (!g_running.load(std::memory_order_relaxed)) {
            CloseHandle(pipe);
            break;
        }
        if (connected) {
            std::thread(ServePipeClient, pipe).detach();
        } else {
            CloseHandle(pipe);
        }
    }
    DriverLog("driver_monocle: Named pipe server stopped\n");
}

// ============================================================================
// Server Tracked Device Provider
// ============================================================================
struct MonocleServerProvider {
    const ServerProviderVTable* vtbl;
};

vr::EVRInitError Provider_Init(void*, vr::IVRDriverContext* pDriverContext) {
    VR_INIT_SERVER_DRIVER_CONTEXT(pDriverContext);
    g_lastAppliedShmSeq.store(0, std::memory_order_release);
    g_inStandby.store(false, std::memory_order_release);
    g_lastUserActivitySeq.store(0, std::memory_order_release);
    g_wakePulseFrames.store(0, std::memory_order_release);

    if (!IsMonocleHostRunning()) {
        g_driverActivated.store(false, std::memory_order_release);
        DriverLog("driver_monocle: Host beacon '%s' not found; skipping virtual HMD activation (HmdNotFound)\n",
                  kHostRunningEventName);
        VR_CLEANUP_SERVER_DRIVER_CONTEXT();
        return vr::VRInitError_Init_HmdNotFound;
    }

    g_driverActivated.store(true, std::memory_order_release);
    g_dashboardActive.store(true, std::memory_order_relaxed);
    g_sceneAppPid.store(0, std::memory_order_relaxed);
    DriverLog("driver_monocle: Init starting (host beacon active)\n");
    if (vr::VRSettings() != nullptr) {
        vr::VRSettings()->SetBool(vr::k_pch_SteamVR_Section, "haveStartedTutorialForNativeChaperoneDriver", true);
        vr::VRSettings()->SetBool("driver_vrlink", "requestedDashboardTutorialForHands", true);
    }
    InitSharedMemory();
    LoadDisplaySettings();
    UpdateDashboardTelemetryFlags();

    g_hmd.virtualDisplay.presentEvent = CreateEventA(nullptr, FALSE, FALSE, nullptr);
    g_hmd.virtualDisplay.waitableTimer = CreateWaitableTimerExW(
        nullptr, nullptr, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
    if (!g_hmd.virtualDisplay.waitableTimer) {
        g_hmd.virtualDisplay.waitableTimer = CreateWaitableTimerExW(nullptr, nullptr, 0, TIMER_ALL_ACCESS);
    }
    g_hmd.virtualDisplay.lastVsyncNs.store(SteadyNowNs(), std::memory_order_release);
    g_hmd.virtualDisplay.nextVsyncNs = 0;

    const vr::HmdQuaternionf_t hangQ = QuatFromEulerXYZ(-73.0f * static_cast<float>(kDegToRad), 0.0f, 0.0f);
    g_hmd.poseSlot.Store(MakePose(0.0, 1.65, 0.0, 0.0, 0.0, 0.0, 1.0, true));
    g_left.poseSlot.Store(MakePose(-0.22, 1.15, -0.10, hangQ.x, hangQ.y, hangQ.z, hangQ.w, true));
    g_right.poseSlot.Store(MakePose(0.22, 1.15, -0.10, hangQ.x, hangQ.y, hangQ.z, hangQ.w, true));

    auto* host = vr::VRServerDriverHost();
    if (!host) {
        return vr::VRInitError_Driver_Failed;
    }

    const bool okHmd = host->TrackedDeviceAdded(
        "monocle_hmd", vr::TrackedDeviceClass_HMD,
        reinterpret_cast<vr::ITrackedDeviceServerDriver*>(&g_hmd));
    const bool okLeft = host->TrackedDeviceAdded(
        "monocle_controller_left", vr::TrackedDeviceClass_Controller,
        reinterpret_cast<vr::ITrackedDeviceServerDriver*>(&g_left));
    const bool okRight = host->TrackedDeviceAdded(
        "monocle_controller_right", vr::TrackedDeviceClass_Controller,
        reinterpret_cast<vr::ITrackedDeviceServerDriver*>(&g_right));

    DriverLog("driver_monocle: TrackedDeviceAdded hmd=%d left=%d right=%d\n",
              okHmd ? 1 : 0, okLeft ? 1 : 0, okRight ? 1 : 0);

    g_pipeName = GetPipeName();
    g_running.store(true, std::memory_order_relaxed);
    g_pipeThread = std::thread(PipeServerLoop);

    return vr::VRInitError_None;
}

void Provider_Cleanup(void*) {
    const bool wasActivated = g_driverActivated.exchange(false, std::memory_order_acq_rel);
    if (!wasActivated) {
        VR_CLEANUP_SERVER_DRIVER_CONTEXT();
        return;
    }

    DriverLog("driver_monocle: Cleanup\n");
    g_running.store(false, std::memory_order_relaxed);

    if (g_hmd.virtualDisplay.presentEvent) {
        SetEvent(g_hmd.virtualDisplay.presentEvent);
    }

    if (!g_pipeName.empty()) {
        HANDLE h = CreateFileA(g_pipeName.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
        if (h != INVALID_HANDLE_VALUE) {
            CloseHandle(h);
        }
    }
    if (g_pipeThread.joinable()) {
        g_pipeThread.join();
    }

    if (g_hmd.virtualDisplay.waitableTimer) {
        CloseHandle(g_hmd.virtualDisplay.waitableTimer);
        g_hmd.virtualDisplay.waitableTimer = nullptr;
    }
    if (g_hmd.virtualDisplay.presentEvent) {
        CloseHandle(g_hmd.virtualDisplay.presentEvent);
        g_hmd.virtualDisplay.presentEvent = nullptr;
    }

    CleanupSharedMemory();
    VR_CLEANUP_SERVER_DRIVER_CONTEXT();
}

const char* const* Provider_GetInterfaceVersions(void*) {
    return vr::k_InterfaceVersions;
}

// High-frequency lock-free per-frame pump: no 16ms throttle, zero mutex contention on hot path.
void Provider_RunFrame(void*) {
    if (!g_driverActivated.load(std::memory_order_acquire)) return;
    TouchDriverHeartbeat();

    auto* host = vr::VRServerDriverHost();
    if (!host) return;

    vr::VREvent_t ev{};
    bool dashFlagsDirty = false;
    while (host->PollNextEvent(&ev, sizeof(ev))) {
        if (ev.eventType == vr::VREvent_Input_HapticVibration) {
            const auto& hv = ev.data.hapticVibration;
            uint32_t hand = 1u; // default right
            if (hv.componentHandle == g_left.hapticHandle || hv.containerHandle == g_left.propContainer) {
                hand = 0u;
            } else if (hv.componentHandle == g_right.hapticHandle || hv.containerHandle == g_right.propContainer) {
                hand = 1u;
            }
            PushHapticEventToShm(hand, hv.fDurationSeconds, hv.fFrequency, hv.fAmplitude);
        } else if (ev.eventType == vr::VREvent_DashboardActivated) {
            g_dashboardActive.store(true, std::memory_order_relaxed);
            dashFlagsDirty = true;
        } else if (ev.eventType == vr::VREvent_DashboardDeactivated) {
            g_dashboardActive.store(false, std::memory_order_relaxed);
            dashFlagsDirty = true;
        } else if (ev.eventType == vr::VREvent_SceneApplicationChanged) {
            g_sceneAppPid.store(ev.data.process.pid, std::memory_order_relaxed);
            dashFlagsDirty = true;
        } else if (ev.eventType == vr::VREvent_ProcessDisconnected) {
            const uint32_t curPid = g_sceneAppPid.load(std::memory_order_relaxed);
            if (curPid != 0u && ev.data.process.pid == curPid) {
                g_sceneAppPid.store(0u, std::memory_order_relaxed);
                dashFlagsDirty = true;
            }
        } else if (ev.eventType == vr::VREvent_EnterStandbyMode) {
            g_inStandby.store(true, std::memory_order_release);
            const uint32_t hmdId = g_hmd.objectId.load(std::memory_order_acquire);
            vr::DriverPose_t activePose = g_hmd.poseSlot.Load();
            activePose.vecAngularVelocity[1] = 0.03;
            PushPoseToSteamVr(hmdId, activePose);
            if (g_hmd.proximityHandle != vr::k_ulInvalidInputComponentHandle && vr::VRDriverInput()) {
                g_hmd.proximityActive.store(true, std::memory_order_relaxed);
                vr::VRDriverInput()->UpdateBooleanComponent(g_hmd.proximityHandle, true, 0.0);
            }
        } else if (ev.eventType == vr::VREvent_LeaveStandbyMode) {
            g_inStandby.store(false, std::memory_order_release);
        }
    }
    if (dashFlagsDirty) {
        UpdateDashboardTelemetryFlags();
    }

    ShmHostBlock shmHost{};
    uint64_t shmSeq = 0;
    if (TryReadShmHostBlock(shmHost, shmSeq) && shmSeq != g_lastAppliedShmSeq.load(std::memory_order_acquire)) {
        g_lastAppliedShmSeq.store(shmSeq, std::memory_order_release);

        if (shmHost.userActivitySeq != g_lastUserActivitySeq.load(std::memory_order_relaxed)) {
            g_lastUserActivitySeq.store(shmHost.userActivitySeq, std::memory_order_relaxed);
            g_wakePulseFrames.store(8, std::memory_order_release);
        }

        vr::DriverPose_t hmdPose = PoseFromShm(shmHost.hmd);
        const vr::DriverPose_t leftPose = PoseFromShm(shmHost.leftHand);
        const vr::DriverPose_t rightPose = PoseFromShm(shmHost.rightHand);

        const int wakeLeft = g_wakePulseFrames.load(std::memory_order_acquire);
        if (wakeLeft > 0) {
            g_wakePulseFrames.fetch_sub(1, std::memory_order_acq_rel);
            const double angMagSq =
                hmdPose.vecAngularVelocity[0] * hmdPose.vecAngularVelocity[0] +
                hmdPose.vecAngularVelocity[1] * hmdPose.vecAngularVelocity[1] +
                hmdPose.vecAngularVelocity[2] * hmdPose.vecAngularVelocity[2];
            if (angMagSq < 0.0004) {
                hmdPose.vecAngularVelocity[1] = (wakeLeft & 1) ? 0.03 : -0.03;
            }
        }

        g_hmd.poseSlot.Store(hmdPose);
        g_left.poseSlot.Store(leftPose);
        g_right.poseSlot.Store(rightPose);

        const uint32_t hmdId = g_hmd.objectId.load(std::memory_order_acquire);
        const uint32_t leftId = g_left.objectId.load(std::memory_order_acquire);
        const uint32_t rightId = g_right.objectId.load(std::memory_order_acquire);

        PushPoseToSteamVr(hmdId, hmdPose);
        PushPoseToSteamVr(leftId, leftPose);
        PushPoseToSteamVr(rightId, rightPose);

        if (g_hmd.proximityHandle != vr::k_ulInvalidInputComponentHandle && vr::VRDriverInput()) {
            const bool prox = (shmHost.hmd.flags & kPoseFlagProximity) != 0u || hmdPose.deviceIsConnected;
            g_hmd.proximityActive.store(prox, std::memory_order_relaxed);
            vr::VRDriverInput()->UpdateBooleanComponent(g_hmd.proximityHandle, prox, 0.0);
        }

        g_left.ApplyShmInput(shmHost.leftInput);
        g_right.ApplyShmInput(shmHost.rightInput);
    } else if (g_inStandby.load(std::memory_order_acquire) && g_wakePulseFrames.load(std::memory_order_acquire) > 0) {
        const int wakeLeft = g_wakePulseFrames.fetch_sub(1, std::memory_order_acq_rel);
        const uint32_t hmdId = g_hmd.objectId.load(std::memory_order_acquire);
        vr::DriverPose_t activePose = g_hmd.poseSlot.Load();
        activePose.vecAngularVelocity[1] = (wakeLeft & 1) ? 0.03 : -0.03;
        PushPoseToSteamVr(hmdId, activePose);
        if (g_hmd.proximityHandle != vr::k_ulInvalidInputComponentHandle && vr::VRDriverInput()) {
            g_hmd.proximityActive.store(true, std::memory_order_relaxed);
            vr::VRDriverInput()->UpdateBooleanComponent(g_hmd.proximityHandle, true, 0.0);
        }
    }
}

bool Provider_ShouldBlockStandbyMode(void*) {
    return g_driverActivated.load(std::memory_order_acquire);
}
void Provider_EnterStandby(void*) {
    g_inStandby.store(true, std::memory_order_release);
}
void Provider_LeaveStandby(void*) {
    g_inStandby.store(false, std::memory_order_release);
}

const ServerProviderVTable g_providerVTable = {
    Provider_Init,
    Provider_Cleanup,
    Provider_GetInterfaceVersions,
    Provider_RunFrame,
    Provider_ShouldBlockStandbyMode,
    Provider_EnterStandby,
    Provider_LeaveStandby,
};

MonocleServerProvider g_provider{&g_providerVTable};

} // namespace monocle

extern "C" __declspec(dllexport) void* HmdDriverFactory(const char* pInterfaceName, int* pReturnCode) {
    if (pInterfaceName && std::strcmp(vr::IServerTrackedDeviceProvider_Version, pInterfaceName) == 0) {
        if (pReturnCode) *pReturnCode = vr::VRInitError_None;
        return &monocle::g_provider;
    }
    if (pReturnCode) {
        *pReturnCode = vr::VRInitError_Init_InterfaceNotFound;
    }
    return nullptr;
}
