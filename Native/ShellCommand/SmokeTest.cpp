#include <windows.h>
#include <shobjidl.h>
#include <wrl.h>
#include <iostream>
using namespace Microsoft::WRL;
extern "C" HRESULT __stdcall DllGetClassObject(REFCLSID,REFIID,void**);
extern "C" HRESULT __stdcall DllCanUnloadNow();
int main() {
    const CLSID id={0x40e833b8,0x94ed,0x49ae,{0x96,0x8b,0x24,0xb2,0xa2,0x8b,0xdd,0x79}};
    auto check=[](bool ok){if(!ok){std::cerr<<"FAIL shell command contract\n";exit(1);}};
    check(DllCanUnloadNow()==S_OK);
    ComPtr<IClassFactory> factory;
    check(SUCCEEDED(DllGetClassObject(id,IID_PPV_ARGS(&factory))));
    check(DllCanUnloadNow()==S_FALSE);
    ComPtr<IExplorerCommand> command;
    check(SUCCEEDED(factory->CreateInstance(nullptr,IID_PPV_ARGS(&command))));
    PWSTR title=nullptr;check(SUCCEEDED(command->GetTitle(nullptr,&title)) && title);CoTaskMemFree(title);
    GUID actual{};check(SUCCEEDED(command->GetCanonicalName(&actual)) && actual==id);
    EXPCMDSTATE state=ECS_ENABLED;
    check(SUCCEEDED(command->GetState(nullptr,FALSE,&state)) && state==ECS_HIDDEN);
    check(FAILED(command->Invoke(nullptr,nullptr)));
    factory->LockServer(TRUE);command.Reset();factory->LockServer(FALSE);factory.Reset();
    check(DllCanUnloadNow()==S_OK);
    std::cout<<"PASS: COM lifetime, title, CLSID, hidden outside package, invalid invocation\n";
}
