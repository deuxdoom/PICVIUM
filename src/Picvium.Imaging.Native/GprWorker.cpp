// Picvium GPR worker (T1-FMT-C3c): converts one VC-5 GoPro GPR into an uncompressed DNG with the GoPro GPR SDK.
// Runs as an isolated child process (memory-capped Windows job, killed on cancel or timeout); the app develops the DNG.
// Protocol (little-endian). Request on stdin: "PVGR", u32 version=1, u64 size, then the GPR bytes.
// Response on the original stdout: "PVGR", i32 status, u32 width, u32 height, u64 size, then the DNG bytes (status 0).
#include "gpr.h"
#include "expat.h"
#include <windows.h>
#include <cstdint>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <new>

// The SDK bundles an unpatched Expat 2.1.0 for XMP. GPR conversion needs no XMP, so Expat is not linked: every parse
// fails as invalid XML, which the DNG SDK ignores (dng_metadata::SetXMP), and untrusted XML never reaches a parser.
extern "C" {
static char gNoParser;
XML_Parser XMLCALL XML_ParserCreateNS(const XML_Char*, XML_Char) { return reinterpret_cast<XML_Parser>(&gNoParser); }
void XMLCALL XML_ParserFree(XML_Parser) {}
void XMLCALL XML_SetUserData(XML_Parser, void*) {}
void XMLCALL XML_SetNamespaceDeclHandler(XML_Parser, XML_StartNamespaceDeclHandler, XML_EndNamespaceDeclHandler) {}
void XMLCALL XML_SetElementHandler(XML_Parser, XML_StartElementHandler, XML_EndElementHandler) {}
void XMLCALL XML_SetCharacterDataHandler(XML_Parser, XML_CharacterDataHandler) {}
void XMLCALL XML_SetCdataSectionHandler(XML_Parser, XML_StartCdataSectionHandler, XML_EndCdataSectionHandler) {}
void XMLCALL XML_SetProcessingInstructionHandler(XML_Parser, XML_ProcessingInstructionHandler) {}
void XMLCALL XML_SetCommentHandler(XML_Parser, XML_CommentHandler) {}
void XMLCALL XML_SetStartDoctypeDeclHandler(XML_Parser, XML_StartDoctypeDeclHandler) {}
enum XML_Status XMLCALL XML_Parse(XML_Parser, const char*, int, int) { return XML_STATUS_ERROR; }
enum XML_Status XMLCALL XML_StopParser(XML_Parser, XML_Bool) { return XML_STATUS_ERROR; }
enum XML_Error XMLCALL XML_GetErrorCode(XML_Parser) { return XML_ERROR_SYNTAX; }
const XML_LChar* XMLCALL XML_ErrorString(enum XML_Error) { return "XMP parsing is disabled"; }
XML_Size XMLCALL XML_GetCurrentLineNumber(XML_Parser) { return 0; }
}

namespace {
const uint64_t MaxInput = 512ull << 20; // same as the app's RAW file-size guard
enum Status : int32_t { Ok = 0, BadRequest = 1, ParseFailed = 2, ConvertFailed = 3, OutOfMemory = 4, Failed = 5 };

#pragma pack(push, 1)
struct Request { char magic[4]; uint32_t version; uint64_t size; };
struct Response { char magic[4]; int32_t status; uint32_t width, height; uint64_t size; };
#pragma pack(pop)

bool ReadAll(HANDLE handle, void* data, uint64_t size) {
    auto bytes = static_cast<char*>(data);
    while (size > 0) {
        DWORD chunk = size > (1u << 20) ? (1u << 20) : static_cast<DWORD>(size), done = 0;
        if (!ReadFile(handle, bytes, chunk, &done, nullptr) || done == 0) return false;
        bytes += done; size -= done;
    }
    return true;
}

// The SDK is not hardened against malformed VC-5 data (random payload damage crashed it in the C3c probe). Before any
// input is read, the worker drops to low integrity (no writes to the user's files, registry or processes) and forbids
// new executable memory; both are required. The remaining mitigations are best effort.
bool Harden() {
    HANDLE token = nullptr;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_DEFAULT | TOKEN_QUERY, &token)) return false;
    SID_IDENTIFIER_AUTHORITY authority = SECURITY_MANDATORY_LABEL_AUTHORITY;
    PSID low = nullptr;
    bool lowered = false;
    if (AllocateAndInitializeSid(&authority, 1, SECURITY_MANDATORY_LOW_RID, 0, 0, 0, 0, 0, 0, 0, &low)) {
        TOKEN_MANDATORY_LABEL label = {};
        label.Label.Attributes = SE_GROUP_INTEGRITY;
        label.Label.Sid = low;
        lowered = SetTokenInformation(token, TokenIntegrityLevel, &label, sizeof(label) + GetLengthSid(low)) != 0;
        FreeSid(low);
    }
    CloseHandle(token);
    PROCESS_MITIGATION_DYNAMIC_CODE_POLICY code = {};
    code.ProhibitDynamicCode = 1;
    if (!lowered || !SetProcessMitigationPolicy(ProcessDynamicCodePolicy, &code, sizeof(code))) return false;
    PROCESS_MITIGATION_EXTENSION_POINT_DISABLE_POLICY extensions = {};
    extensions.DisableExtensionPoints = 1;
    SetProcessMitigationPolicy(ProcessExtensionPointDisablePolicy, &extensions, sizeof(extensions));
    PROCESS_MITIGATION_IMAGE_LOAD_POLICY images = {};
    images.NoRemoteImages = 1;
    images.NoLowMandatoryLabelImages = 1;
    images.PreferSystem32Images = 1;
    SetProcessMitigationPolicy(ProcessImageLoadPolicy, &images, sizeof(images));
    PROCESS_MITIGATION_STRICT_HANDLE_CHECK_POLICY handles = {};
    handles.RaiseExceptionOnInvalidHandleReference = 1;
    handles.HandleExceptionsPermanentlyEnabled = 1;
    SetProcessMitigationPolicy(ProcessStrictHandleCheckPolicy, &handles, sizeof(handles));
    return true;
}

bool WriteAll(HANDLE handle, const void* data, uint64_t size) {
    auto bytes = static_cast<const char*>(data);
    while (size > 0) {
        DWORD chunk = size > (1u << 20) ? (1u << 20) : static_cast<DWORD>(size), done = 0;
        if (!WriteFile(handle, bytes, chunk, &done, nullptr) || done == 0) return false;
        bytes += done; size -= done;
    }
    return true;
}
}

int main() {
    // No error dialogs: a fault ends this process and the app reports the file as unreadable.
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX | SEM_NOOPENFILEERRORBOX);
    HANDLE input = GetStdHandle(STD_INPUT_HANDLE), output = nullptr;
    if (!DuplicateHandle(GetCurrentProcess(), GetStdHandle(STD_OUTPUT_HANDLE), GetCurrentProcess(), &output, 0, FALSE,
            DUPLICATE_SAME_ACCESS)) return Failed;
    // SDK diagnostics must never reach the protocol stream.
    std::freopen("NUL", "w", stdout);
    std::freopen("NUL", "w", stderr);

    Response response = {{'P', 'V', 'G', 'R'}, BadRequest, 0, 0, 0};
    Request request = {};
    gpr_buffer source = {}, converted = {};
    gpr_parameters parameters;
    gpr_parameters_set_defaults(&parameters);
    if (!Harden()) response.status = Failed;
    else if (ReadAll(input, &request, sizeof(request)) && std::memcmp(request.magic, "PVGR", 4) == 0 && request.version == 1
        && request.size >= 8 && request.size <= MaxInput) {
        source.size = static_cast<size_t>(request.size);
        source.buffer = std::malloc(source.size);
        if (!source.buffer) response.status = OutOfMemory;
        else if (ReadAll(input, source.buffer, request.size)) {
            gpr_allocator allocator = {std::malloc, std::free};
            try {
                if (!gpr_parse_metadata(&allocator, &source, &parameters)) response.status = ParseFailed;
                else {
                    response.width = parameters.input_width;
                    response.height = parameters.input_height;
                    response.status = gpr_convert_gpr_to_dng(&allocator, &parameters, &source, &converted) && converted.buffer
                        ? Ok : ConvertFailed;
                }
            } catch (const std::bad_alloc&) { response.status = OutOfMemory; }
            catch (...) { response.status = Failed; }
        }
    }
    std::free(source.buffer);
    source.buffer = nullptr;
    if (response.status == Ok) response.size = converted.size;
    const bool written = WriteAll(output, &response, sizeof(response))
        && (response.status != Ok || WriteAll(output, converted.buffer, converted.size));
    std::free(converted.buffer);
    CloseHandle(output);
    return written ? response.status : Failed;
}
