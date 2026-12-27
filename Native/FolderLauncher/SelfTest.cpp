#include "FolderLauncher.cpp"
#include <sstream>
#include <iostream>
void Check(bool result) { if (!result) throw std::runtime_error("Self test failed"); }
int main() {
    for (const std::wstring input : {L"C:\\", L"C:\\folder name", L"\\\\server\\share\\", L"C:\\日本語", L"quote\"test"}) {
        int count = 0; auto args = CommandLineToArgvW((L"test.exe --open " + Quote(input)).c_str(), &count);
        Check(args && count == 3 && args[2] == input); LocalFree(args);
    }
    auto number = [](std::ostream& out, DWORD n) { out.write(reinterpret_cast<char*>(&n), 4); };
    auto text = [&](std::ostream& out, const std::wstring& t) { number(out, static_cast<DWORD>(t.size())); out.write(reinterpret_cast<const char*>(t.data()), t.size()*2); };
    std::stringstream stream;
    number(stream,0x31525444); text(stream,L"Family"); text(stream,L"Family!App"); text(stream,L"command");
    number(stream,REG_EXPAND_SZ); text(stream,L"%SystemRoot%");
    for(int i=0;i<2;i++) { number(stream,0); number(stream,0); text(stream,L""); number(stream,REG_SZ); text(stream,L""); }
    auto bytes=stream.str(); auto state=Read(stream); Check(state.previous.type==REG_EXPAND_SZ && state.entries[0].command.type==0);
    for(size_t i=0;i<bytes.size();i++) {
        std::istringstream truncated(bytes.substr(0,i)); bool rejected=false;
        try { Read(truncated); } catch(const std::exception&) { rejected=true; } Check(rejected);
    }
    std::istringstream trailing(bytes+"x"); bool rejected=false;
    try { Read(trailing); } catch(const std::exception&) { rejected=true; } Check(rejected);
    // The real restoration code runs only under a unique test key, never Explorer's keys.
    std::wstring testRoot = L"Software\\DirTrail\\Tests\\FolderLauncher-" + std::to_wstring(GetCurrentProcessId()) + L"-" + std::to_wstring(GetTickCount64());
    std::wstring testOpen = testRoot + L"\\open\\command", testExplore = testRoot + L"\\explore\\command";
    rootKey = testRoot.c_str(); commands[0] = testOpen.c_str(); commands[1] = testExplore.c_str();
    auto put = [](const wchar_t* path,const wchar_t* name,const std::wstring& value) {
        HKEY key=nullptr; Check(RegCreateKeyExW(HKEY_CURRENT_USER,path,0,nullptr,0,KEY_ALL_ACCESS,nullptr,&key,nullptr)==ERROR_SUCCESS);
        Check(RestoreValue(key,name,Value{REG_SZ,value})); RegCloseKey(key);
    };
    auto get = [](const wchar_t* path,const wchar_t* name) {
        HKEY key=nullptr; Check(RegOpenKeyExW(HKEY_CURRENT_USER,path,0,KEY_QUERY_VALUE,&key)==ERROR_SUCCESS);
        std::wstring value; RegistryText(key,name,value); RegCloseKey(key); return value;
    };
    State restore{}; restore.command=L"our-launcher"; restore.previous={REG_SZ,L"prior-verb"};
    restore.entries[0]={true,{REG_EXPAND_SZ,L"%SystemRoot%\\explorer.exe"},{0,L""}};
    restore.entries[1]={false,{0,L""},{0,L""}};
    put(rootKey,L"",L"open");
    for(size_t i=0;i<2;++i) { put(commands[i],L"",restore.command); put(commands[i],L"DelegateExecute",L""); }
    Check(Recover(restore)); Check(get(rootKey,L"")==L"prior-verb");
    Check(get(commands[0],L"")==L"%SystemRoot%\\explorer.exe");
    Check(Recover(restore)); // Idempotent, including previously absent values.
    put(rootKey,L"",L"other-default"); put(commands[0],L"",L"other-app"); put(commands[0],L"DelegateExecute",L"other-delegate");
    Check(Recover(restore)); Check(get(rootKey,L"")==L"other-default" && get(commands[0],L"")==L"other-app" && get(commands[0],L"DelegateExecute")==L"other-delegate");
    // The four folder commands and Recycle Bin use the new recovery format; all keys stay in the fixture.
    std::wstring testFolderOpen = testRoot + L"\\folder\\open\\command";
    std::wstring testFolderExplore = testRoot + L"\\folder\\explore\\command";
    commands[2] = testFolderOpen.c_str(); commands[3] = testFolderExplore.c_str();
    std::wstring testRecycleOpen = testRoot + L"\\recycle\\open\\command";
    commands[4] = testRecycleOpen.c_str();
    std::stringstream modern;
    number(modern,0x34525444); text(modern,L"Family"); text(modern,L"Family!App"); text(modern,L"C:\\DirTrail.FolderLauncher.exe");
    number(modern,0); text(modern,L"");
    for(int i=0;i<5;++i) {
        number(modern,1); number(modern,1);
        number(modern,REG_SZ); text(modern,L"previous-command"); number(modern,REG_SZ); text(modern,L"previous-delegate");
    }
    auto modernBytes=modern.str();
    auto newState=Read(modern);
    Check(newState.modern);
    for(size_t i=0;i<5;++i) {
        Check(newState.enabled[i]);
        put(commands[i],L"",Expected(newState,i)); put(commands[i],L"DelegateExecute",L"");
    }
    Check(get(commands[4],L"") == Quote(newState.command) + L" --open \"shell:RecycleBinFolder\"");
    Check(Recover(newState));
    for(size_t i=0;i<5;++i)
        Check(get(commands[i],L"")==L"previous-command" && get(commands[i],L"DelegateExecute")==L"previous-delegate");
    Check(get(rootKey,L"")==L"other-default");
    put(commands[4],L"",L"another-recycle-handler");
    Check(Recover(newState)); Check(get(commands[4],L"")==L"another-recycle-handler");
    std::istringstream extra(modernBytes+"x"); rejected=false;
    try { Read(extra); } catch(const std::exception&) { rejected=true; } Check(rejected);
    Check(RegDeleteTreeW(HKEY_CURRENT_USER,testRoot.c_str())==ERROR_SUCCESS);
    std::cout << "PASS: argument quoting, recovery format, truncated/corrupt recovery rejection, restoration and foreign registration preservation.\n";
}
