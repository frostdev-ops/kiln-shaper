// Shaper's screen pictures: what Kiln's offline UI preview (tools/ui-preview in the Kiln repository) leaves out.
// - kiln.render's table with a camera the picture sets (in the game the camera comes from a game hook)
// - the world behind the pictures: a plain dark landscape seen through the same camera, so marked areas sit on its ground
// Everything else in the library is Kiln's own drawing code, unchanged. Built by build-shim.sh.
#include <algorithm>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <string>
#include <vector>

#include "services/kiln_render.h"
#include "render_math.h"
#include "imgui.h"
#include "imgui_internal.h"
#include "ui.h"

namespace kui { const void* render_table(); }

namespace {
krender::Camera g_cam{{0, 0, 0}, {0, 0, 0, 1}, 1.0471976f, 0.1f};
double g_ground = 0;
uint64_t g_frames = 0;
float g_w = 1920, g_h = 1080;

KilnResult KILN_CALL cam_status(KilnRenderStatus* out) {
    if (!out || out->size < sizeof(KilnRenderStatus)) return KILN_ERR_INVALID_ARGUMENT;
    std::memset(out, 0, sizeof *out);
    out->size = sizeof *out;
    out->camera = out->camera_valid = 1;
    out->camera_frames = ++g_frames;
    out->frame_holders = 1;
    return KILN_OK;
}
KilnResult KILN_CALL cam_acquire(KilnOwner, KilnHandle* out) {
    if (out) *out = 1;
    return KILN_OK;
}
KilnResult KILN_CALL cam_release(KilnHandle) { return KILN_OK; }
KilnResult KILN_CALL cam_camera(KilnRenderCamera* out) {
    if (!out || out->size < sizeof(KilnRenderCamera)) return KILN_ERR_INVALID_ARGUMENT;
    std::memset(out, 0, sizeof *out);
    out->size = sizeof *out;
    out->valid = out->available = 1;
    for (int i = 0; i < 3; ++i) out->position[i] = g_cam.pos[i];
    std::memcpy(out->rotation, g_cam.rot, sizeof out->rotation);
    out->fov_y = g_cam.fov_y;
    out->aspect = g_w / g_h;
    out->near_plane = g_cam.near_plane;
    out->far_plane = 4000;
    out->distance = 5;
    out->frame = ++g_frames;
    return KILN_OK;
}
bool KILN_CALL cam_project(const double world[3], float w, float h, float out[3]) {
    if (!world || !out) return false;
    return krender::project(g_cam, world, w > 0 ? w : g_w, h > 0 ? h : g_h, out);
}

float hash(int x, int z) {
    uint32_t n = static_cast<uint32_t>(x) * 374761393u + static_cast<uint32_t>(z) * 668265263u;
    n = (n ^ (n >> 13)) * 1274126177u;
    return static_cast<float>((n ^ (n >> 16)) & 0xffff) / 65535.f;
}
float noise(double x, double z) {
    const int ix = static_cast<int>(std::floor(x)), iz = static_cast<int>(std::floor(z));
    float fx = static_cast<float>(x - ix), fz = static_cast<float>(z - iz);
    fx = fx * fx * (3 - 2 * fx), fz = fz * fz * (3 - 2 * fz);
    const float a = hash(ix, iz), b = hash(ix + 1, iz), c = hash(ix, iz + 1), d = hash(ix + 1, iz + 1);
    return (a + (b - a) * fx) * (1 - fz) + (c + (d - c) * fx) * fz;
}
}  // namespace

extern "C" {
__attribute__((visibility("default"))) const void* shaper_render_table() {
    static KilnRenderApi t;
    std::memcpy(&t, kui::render_table(), sizeof t);
    t.status = &cam_status;
    t.acquire_frames = &cam_acquire;
    t.release = &cam_release;
    t.camera = &cam_camera;
    t.world_to_screen = &cam_project;
    return &t;
}

// Position (metres), rotation (x y z w), vertical field of view (radians), the ground's height, the picture's size.
__attribute__((visibility("default"))) void shaper_camera(double x, double y, double z, float qx, float qy, float qz, float qw,
                                                          float fov, double ground, int w, int h) {
    g_cam = {{x, y, z}, {qx, qy, qz, qw}, fov, 0.1f};
    g_ground = ground;
    g_w = static_cast<float>(w), g_h = static_cast<float>(h);
}

// The windows and child regions drawn last frame, one per line: name, x, y, width, height, the height of what is inside, the
// room for it, how far it scrolls. For measuring what a card's body needs against what it gets.
__attribute__((visibility("default"))) int shaper_windows(char* buf, int cap) {
    std::string out;
    for (const ImGuiWindow* w : GImGui->Windows) {
        if (!w->WasActive || w->Hidden) continue;
        char line[512];
        std::snprintf(line, sizeof line, "%s\t%.0f\t%.0f\t%.0f\t%.0f\t%.0f\t%.0f\t%.0f\n", w->Name, w->Pos.x, w->Pos.y, w->SizeFull.x,
                      w->SizeFull.y, w->ContentSize.y, w->InnerRect.GetHeight() - w->WindowPadding.y * 2, w->ScrollMax.y);
        out += line;
    }
    const int n = std::min<int>(static_cast<int>(out.size()), cap);
    std::memcpy(buf, out.data(), static_cast<size_t>(n));
    return n;
}

// theme_shim.cpp's own backdrop is renamed at compile time (build-shim.sh), so this one is the world behind the picture.
__attribute__((visibility("default"))) int kiln_preview_theme_backdrop(uint8_t* rgba, int w, int h) {
    // drawn once per camera, then copied
    static std::vector<uint8_t> kept;
    static krender::Camera kept_cam{};
    const size_t bytes = static_cast<size_t>(w) * h * 4;
    if (kept.size() == bytes && std::memcmp(&kept_cam, &g_cam, sizeof g_cam) == 0) {
        std::memcpy(rgba, kept.data(), bytes);
        return 1;
    }
    const double t = std::tan(g_cam.fov_y * 0.5), aspect = static_cast<double>(w) / h;
    for (int y = 0; y < h; ++y)
        for (int x = 0; x < w; ++x) {
            const double v[3] = {((x + .5) / w * 2 - 1) * t * aspect, (1 - (y + .5) / h * 2) * t, 1};
            double d[3];
            krender::quat_rotate(g_cam.rot, v, d);
            const double len = std::sqrt(d[0] * d[0] + d[1] * d[1] + d[2] * d[2]);
            const float up = static_cast<float>(d[1] / len);
            float r, g, b;
            const double yaw = std::atan2(d[0], d[2]);
            const float hill = .035f + .05f * noise(yaw * 5 + 40, 3) + .02f * noise(yaw * 17 + 9, 7);
            const float near_hill = .012f + .03f * noise(yaw * 9 + 11, 21) + .012f * noise(yaw * 40, 5);
            if (up > 0 || d[1] >= -1e-6) {
                const float s = std::clamp(up * 2.2f, 0.f, 1.f);
                r = 92 - 50 * s, g = 100 - 46 * s, b = 112 - 38 * s;
                if (up < hill) r = 58, g = 68, b = 76;
                if (up < near_hill) r = 40, g = 50, b = 48;
            } else {
                const double k = (g_ground - g_cam.pos[1]) / d[1];
                const double gx = g_cam.pos[0] + d[0] * k, gz = g_cam.pos[2] + d[2] * k;
                const float n = .5f * noise(gx * .35, gz * .35) + .3f * noise(gx * 1.7, gz * 1.7) + .2f * noise(gx * 6, gz * 6);
                r = 46 + 26 * n, g = 56 + 30 * n, b = 38 + 18 * n;
                const float path = std::clamp(1.f - static_cast<float>(std::fabs(gx + 6 + 2 * std::sin(gz * .15))) / 1.6f, 0.f, 1.f);
                r += 30 * path, g += 18 * path, b += 12 * path;
                const float fog = 1 - std::exp(-static_cast<float>(k * len) / 140.f);
                r += (62 - r) * fog, g += (72 - g) * fog, b += (78 - b) * fog;
            }
            uint8_t* o = rgba + (static_cast<size_t>(y) * w + x) * 4;
            o[0] = static_cast<uint8_t>(r), o[1] = static_cast<uint8_t>(g), o[2] = static_cast<uint8_t>(b), o[3] = 255;
        }
    kept.assign(rgba, rgba + bytes);
    kept_cam = g_cam;
    return 1;
}
}
