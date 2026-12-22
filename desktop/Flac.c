#define DR_FLAC_IMPLEMENTATION
#define DR_FLAC_NO_OGG
#include "vendor/dr_flac.h"

#define API __declspec(dllexport)
API drflac* sf_open(const wchar_t* path, int* rate, int* channels, drflac_uint64* length) {
    drflac* f = drflac_open_file_w(path, NULL);
    if (!f) return NULL;
    *rate = f->sampleRate;
    *channels = f->channels;
    *length = f->totalPCMFrameCount;
    return f;
}
API int sf_read(drflac* f, float* samples, int frames) {
    return (int)drflac_read_pcm_frames_f32(f,frames,samples);
}
API int sf_seek(drflac* f, drflac_uint64 frame) {
    return drflac_seek_to_pcm_frame(f,frame);
}
API void sf_close(drflac* f) { drflac_close(f); }
