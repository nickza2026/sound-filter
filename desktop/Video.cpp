#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <wrl/client.h>
#include <new>
using Microsoft::WRL::ComPtr;
#define API extern "C" __declspec(dllexport)
#define TRY(call) do { HRESULT hr_=(call); if(FAILED(hr_)) return hr_; } while(false)

struct VideoReader {
    ComPtr<IMFSourceReader> reader;
    UINT32 width=0,height=0,rows=0;
    LONG stride=0;
    HRESULT open(const wchar_t* path, LONGLONG start){
        ComPtr<IMFAttributes> options;
        TRY(MFCreateAttributes(&options,1));
        TRY(options->SetUINT32(MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING,TRUE));
        TRY(MFCreateSourceReaderFromURL(path,options.Get(),&reader));
        TRY(reader->SetStreamSelection(MF_SOURCE_READER_ALL_STREAMS,FALSE));
        const DWORD video=MF_SOURCE_READER_FIRST_VIDEO_STREAM;
        TRY(reader->SetStreamSelection(video,TRUE));
        ComPtr<IMFMediaType> type,actual;
        TRY(MFCreateMediaType(&type));
        TRY(type->SetGUID(MF_MT_MAJOR_TYPE,MFMediaType_Video));
        TRY(type->SetGUID(MF_MT_SUBTYPE,MFVideoFormat_RGB32));
        TRY(reader->SetCurrentMediaType(video,nullptr,type.Get()));
        TRY(reader->GetCurrentMediaType(video,&actual));
        TRY(MFGetAttributeSize(actual.Get(),MF_MT_FRAME_SIZE,&width,&height));
        if(!width || !height || width>4096 || height>4096) return E_INVALIDARG;
        rows=height;
        UINT32 row=MFGetAttributeUINT32(actual.Get(),MF_MT_DEFAULT_STRIDE,width*4);
        stride=(LONG)row;
        if(start>0) {
            PROPVARIANT target={}; target.vt=VT_I8; target.hVal.QuadPart=start;
            TRY(reader->SetCurrentPosition(GUID_NULL,target));
        }
        return S_OK;
    }
};
API HRESULT video_open(const wchar_t* path,LONGLONG start,VideoReader** handle,UINT32* width,UINT32* height){
    TRY(MFStartup(MF_VERSION));
    auto* v=new(std::nothrow) VideoReader;
    HRESULT hr=v?v->open(path,start):E_OUTOFMEMORY;
    if(FAILED(hr)){delete v; MFShutdown();return hr;}
    *width=v->width;*height=v->height;*handle=v;
    return S_OK;
}
API HRESULT video_next(VideoReader* v,BYTE* dst,int length,LONGLONG* pts) {
    ComPtr<IMFSample> sample;
    DWORD flags=0;
    while(!sample){
        TRY(v->reader->ReadSample(MF_SOURCE_READER_FIRST_VIDEO_STREAM,0,nullptr,&flags,pts,&sample));
        if(flags&MF_SOURCE_READERF_ENDOFSTREAM)return S_FALSE;
        if(flags&MF_SOURCE_READERF_ERROR)return E_FAIL;
        // Some H.264 decoders negotiate the actual stride on their first frame.
        if(flags&MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED){
            ComPtr<IMFMediaType> actual;
            TRY(v->reader->GetCurrentMediaType(MF_SOURCE_READER_FIRST_VIDEO_STREAM,&actual));
            UINT32 w=0,h=0; GUID format;
            TRY(actual->GetGUID(MF_MT_SUBTYPE,&format));
            TRY(MFGetAttributeSize(actual.Get(),MF_MT_FRAME_SIZE,&w,&h));
            // H.264 can pad the coded surface to the next macroblock boundary.
            if(w<v->width || w-v->width>31 || h<v->height || h-v->height>31 || format!=MFVideoFormat_RGB32)return E_INVALIDARG;
            v->rows=h;
            v->stride=(LONG)MFGetAttributeUINT32(actual.Get(),MF_MT_DEFAULT_STRIDE,w*4);
        }
    }
    ComPtr<IMFMediaBuffer> data;
    TRY(sample->ConvertToContiguousBuffer(&data));
    LONG pitch=v->stride;
    DWORD line=v->width*4;
    if(length<0 || (DWORD)length<line*v->height)return E_INVALIDARG;
    ComPtr<IMF2DBuffer> surface;
    BYTE* src=nullptr;
    if(SUCCEEDED(data.As(&surface))){
        TRY(surface->Lock2D(&src,&pitch));
        HRESULT hr=MFCopyImage(dst,line,src,pitch,line,v->height);
        surface->Unlock2D();return hr;
    }
    DWORD size=0;
    TRY(data->Lock(&src,nullptr,&size));
    LONGLONG span=(pitch<0?-(LONGLONG)pitch:pitch);
    HRESULT hr=E_INVALIDARG;
    if(span>=line && span*v->rows<=size){
        if(pitch<0)src+=span*(v->rows-1);
        hr=MFCopyImage(dst,line,src,pitch,line,v->height);
    }
    data->Unlock();return hr;
}
API void video_close(VideoReader* v){delete v; MFShutdown();}
