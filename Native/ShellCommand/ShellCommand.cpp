#include <windows.h>
#include <appmodel.h>
#include <shobjidl.h>
#include <shlobj.h>
#include <shlwapi.h>
#include <wrl.h>
#include <atomic>
#include <string>
using namespace Microsoft::WRL;
static std::atomic<long> objects{0};
static std::atomic<long> locks{0};
// Package manifest and CLSID must agree. No registry self-registration.
static const CLSID CommandId = {0x40e833b8,0x94ed,0x49ae,{0x96,0x8b,0x24,0xb2,0xa2,0x8b,0xdd,0x79}};
static HRESULT Family(std::wstring& value) {
    UINT32 length=0;
    LONG result=GetCurrentPackageFamilyName(&length,nullptr);
    if(result!=ERROR_INSUFFICIENT_BUFFER) return HRESULT_FROM_WIN32(result==ERROR_SUCCESS?ERROR_INVALID_DATA:result);
    value.resize(length);
    result=GetCurrentPackageFamilyName(&length,value.data());
    if(result!=ERROR_SUCCESS) return HRESULT_FROM_WIN32(result);
    value.resize(length-1); return S_OK;
}
static bool Enabled() {
    std::wstring family;
    if(FAILED(Family(family))) return false;
    PWSTR local=nullptr;
    if(FAILED(SHGetKnownFolderPath(FOLDERID_LocalAppData,KF_FLAG_NO_PACKAGE_REDIRECTION,nullptr,&local))) return false;
    std::wstring flag=std::wstring(local)+L"\\Packages\\"+family+L"\\LocalState\\shell-menu.disabled";
    CoTaskMemFree(local);
    DWORD attributes=GetFileAttributesW(flag.c_str());
    if(attributes!=INVALID_FILE_ATTRIBUTES) return false;
    DWORD error=GetLastError();
    return error==ERROR_FILE_NOT_FOUND || error==ERROR_PATH_NOT_FOUND;
}
class Command final : public RuntimeClass<RuntimeClassFlags<ClassicCom>, IExplorerCommand> {
public:
    Command(){++objects;} ~Command(){--objects;}
    IFACEMETHODIMP GetTitle(IShellItemArray*,PWSTR* title) override { return SHStrDupW(PRIMARYLANGID(GetUserDefaultUILanguage()) == LANG_JAPANESE ? L"DirTrailで開く" : L"Open in DirTrail",title); }
    IFACEMETHODIMP GetIcon(IShellItemArray*,PWSTR* icon) override {
        try {
        HMODULE module=nullptr;
        if(!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS|GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
            reinterpret_cast<LPCWSTR>(&CommandId),&module)) return HRESULT_FROM_WIN32(GetLastError());
        wchar_t path[32768];
        DWORD length=GetModuleFileNameW(module,path,ARRAYSIZE(path));
        if(!length || length>=ARRAYSIZE(path)) return E_FAIL;
        std::wstring name(path,length);
        name.resize(name.find_last_of(L"\\/")+1);
        name+=L"Assets\\DirTrail.ico";
        return SHStrDupW(name.c_str(),icon);
        } catch(...) { *icon=nullptr; return E_OUTOFMEMORY; }
    }
    IFACEMETHODIMP GetToolTip(IShellItemArray*,PWSTR* text) override { *text=nullptr; return E_NOTIMPL; }
    IFACEMETHODIMP GetCanonicalName(GUID* id) override { *id=CommandId; return S_OK; }
    IFACEMETHODIMP GetState(IShellItemArray* items,BOOL,EXPCMDSTATE* state) override {
        *state=ECS_HIDDEN;
        try {
        DWORD count=0;
        if(Enabled() && items && SUCCEEDED(items->GetCount(&count)) && count==1) *state=ECS_ENABLED;
        return S_OK;
        } catch(...) { return E_OUTOFMEMORY; }
    }
    IFACEMETHODIMP Invoke(IShellItemArray* items,IBindCtx*) override {
        try {
            if(!Enabled()) return E_ACCESSDENIED;
            DWORD count=0;
            if(!items || FAILED(items->GetCount(&count)) || count!=1) return E_INVALIDARG;
            ComPtr<IShellItem> item;
            HRESULT hr=items->GetItemAt(0,&item); if(FAILED(hr)) return hr;
            PWSTR raw=nullptr;
            hr=item->GetDisplayName(SIGDN_FILESYSPATH,&raw); if(FAILED(hr)) return hr;
            std::wstring path(raw); CoTaskMemFree(raw);
            // Windows paths cannot contain quotes. Duplicate trailing slashes before a closing quote.
            if(path.find(L'"')!=std::wstring::npos) return E_INVALIDARG;
            size_t end=path.find_last_not_of(L'\\');
            size_t trailing=end==std::wstring::npos?path.size():path.size()-end-1;
            std::wstring args=L"--open \""+path+std::wstring(trailing,L'\\')+L"\"";
            std::wstring family; hr=Family(family); if(FAILED(hr)) return hr;
            ComPtr<IApplicationActivationManager> manager;
            hr=CoCreateInstance(CLSID_ApplicationActivationManager,nullptr,CLSCTX_INPROC_SERVER,IID_PPV_ARGS(&manager));
            if(FAILED(hr)) return hr;
            DWORD pid=0;
            return manager->ActivateApplication((family+L"!App").c_str(),args.c_str(),AO_NONE,&pid);
        } catch(...) { return E_FAIL; }
    }
    IFACEMETHODIMP GetFlags(EXPCMDFLAGS* flags) override { *flags=ECF_DEFAULT; return S_OK; }
    IFACEMETHODIMP EnumSubCommands(IEnumExplorerCommand** commands) override { *commands=nullptr; return E_NOTIMPL; }
};
class Factory final : public RuntimeClass<RuntimeClassFlags<ClassicCom>,IClassFactory> {
public:
    Factory(){++objects;} ~Factory(){--objects;}
    IFACEMETHODIMP CreateInstance(IUnknown* outer,REFIID iid,void** result) override {
        *result=nullptr; if(outer) return CLASS_E_NOAGGREGATION;
        auto command=Make<Command>(); return command?command->QueryInterface(iid,result):E_OUTOFMEMORY;
    }
    IFACEMETHODIMP LockServer(BOOL lock) override { if(lock) ++locks; else --locks; return S_OK; }
};
extern "C" HRESULT __stdcall DllGetClassObject(REFCLSID id,REFIID iid,void** value) {
    *value=nullptr; if(id!=CommandId) return CLASS_E_CLASSNOTAVAILABLE;
    auto factory=Make<Factory>(); return factory?factory->QueryInterface(iid,value):E_OUTOFMEMORY;
}
extern "C" HRESULT __stdcall DllCanUnloadNow() { return objects==0 && locks==0?S_OK:S_FALSE; }
