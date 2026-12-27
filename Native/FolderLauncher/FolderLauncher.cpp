#include <windows.h>
#include <appmodel.h>
#include <shlobj.h>
#include <shobjidl.h>
#include <shellapi.h>
#include <filesystem>
#include <fstream>
#include <string>
#include <vector>
#include <stdexcept>
#include <functional>
#include <type_traits>
#include "OpenInFolder.h"

namespace {
const wchar_t* rootKey = L"Software\\Classes\\Directory\\shell";
const wchar_t* commands[] = {
    L"Software\\Classes\\Directory\\shell\\open\\command",
    L"Software\\Classes\\Directory\\shell\\explore\\command",
    L"Software\\Classes\\Folder\\shell\\open\\command",
    L"Software\\Classes\\Folder\\shell\\explore\\command",
    L"Software\\Classes\\CLSID\\{645FF040-5081-101B-9F08-00AA002F954E}\\shell\\open\\command"
};
struct Value { DWORD type; std::wstring text; };
struct Entry { bool existed; Value command, delegate; };
struct State { std::wstring family, app, command; Value previous; Entry entries[5]{}; bool enabled[5]{true,true,false,false,false}; bool modern = false; };
DWORD Number(std::istream& in) {
    DWORD n = 0; if (!in.read(reinterpret_cast<char*>(&n), sizeof(n))) throw std::runtime_error("Truncated recovery state"); return n;
}
std::wstring Text(std::istream& in) {
    DWORD count = Number(in);
    if (count > 32768) throw std::runtime_error("Invalid recovery length");
    std::wstring text(count, L'\0');
    if (!in.read(reinterpret_cast<char*>(text.data()), count * sizeof(wchar_t))) throw std::runtime_error("Truncated recovery text");
    if (text.find(L'\0') != std::wstring::npos) throw std::runtime_error("Invalid recovery text");
    return text;
}
Value ReadValue(std::istream& in) {
    DWORD type = Number(in);
    if (type != 0 && type != REG_SZ && type != REG_EXPAND_SZ) throw std::runtime_error("Invalid registry type");
    return {type, Text(in)};
}
State Read(std::istream& in) {
    DWORD format = Number(in); if (format != 0x31525444 && format != 0x34525444) throw std::runtime_error("Unknown recovery format");
    State s; s.modern = format == 0x34525444; s.family = Text(in); s.app = Text(in); s.command = Text(in); s.previous = ReadValue(in);
    for (size_t i = 0; i < (s.modern ? 5u : 2u); ++i) { auto& e = s.entries[i]; if (s.modern) { DWORD enabled = Number(in); if (enabled > 1) throw std::runtime_error("Invalid scope"); s.enabled[i] = enabled != 0; if (!s.enabled[i]) continue; } DWORD present = Number(in); if (present > 1) throw std::runtime_error("Invalid key flag"); e.existed = present != 0; e.command = ReadValue(in); e.delegate = ReadValue(in); }
    if (s.family.empty() || s.app != s.family + L"!App" || in.peek() != EOF) throw std::runtime_error("Invalid package identity");
    return s;
}
std::wstring Quote(const std::wstring& s) {
    std::wstring result = L"\""; size_t slashes = 0;
    for (wchar_t c : s) {
        if (c == L'\\') { ++slashes; continue; }
        result.append(c == L'"' ? slashes * 2 + 1 : slashes, L'\\'); slashes = 0; result += c;
    }
    result.append(slashes * 2, L'\\'); return result + L'"';
}
bool Equal(const std::wstring& a, const std::wstring& b) { return _wcsicmp(a.c_str(), b.c_str()) == 0; }
bool RegistryText(HKEY key, const wchar_t* name, std::wstring& value) {
    DWORD size = 0, type = 0;
    if (RegQueryValueExW(key, name, nullptr, &type, nullptr, &size) != ERROR_SUCCESS || (type != REG_SZ && type != REG_EXPAND_SZ) || size > 131072 || size % 2) return false;
    std::vector<wchar_t> buffer(size / 2 + 1, 0);
    if (RegQueryValueExW(key, name, nullptr, nullptr, reinterpret_cast<BYTE*>(buffer.data()), &size) != ERROR_SUCCESS) return false;
    value = buffer.data(); return true;
}
bool RestoreValue(HKEY key, const wchar_t* name, const Value& value) {
    LSTATUS status = value.type == 0 ? RegDeleteValueW(key, name) : RegSetValueExW(key, name, 0, value.type,
        reinterpret_cast<const BYTE*>(value.text.c_str()), static_cast<DWORD>((value.text.size() + 1) * sizeof(wchar_t)));
    return status == ERROR_SUCCESS || (value.type == 0 && status == ERROR_FILE_NOT_FOUND);
}
std::wstring Expected(const State& state, size_t index = 0) { return state.modern ? Quote(state.command) + (index == 4 ? L" --open \"shell:RecycleBinFolder\"" : L" --open \"%1\"") : state.command; }
bool Recover(const State& state) {
    bool okay = true;
    // Restore the default verb while the original ownership can still be verified.
    HKEY open = nullptr;
    if (state.enabled[0] && RegOpenKeyExW(HKEY_CURRENT_USER, commands[0], 0, KEY_QUERY_VALUE, &open) == ERROR_SUCCESS) {
        std::wstring command, delegate;
        bool owned = RegistryText(open,L"",command) && Equal(command,Expected(state)) && RegistryText(open,L"DelegateExecute",delegate) && delegate.empty();
        RegCloseKey(open);
        if (owned) {
            HKEY root = nullptr;
            if (RegOpenKeyExW(HKEY_CURRENT_USER, rootKey, 0, KEY_QUERY_VALUE | KEY_SET_VALUE, &root) != ERROR_SUCCESS) return false;
            std::wstring current;
            if (RegistryText(root,L"",current) && (Equal(current,L"open") || Equal(current,L"OpenInDirTrail"))) okay = RestoreValue(root,L"",state.previous);
            RegCloseKey(root);
            if (!okay) return false;
        }
    }
    for (size_t i = 0; i < 5; ++i) {
        if (!state.enabled[i]) continue;
        HKEY key = nullptr;
        auto status = RegOpenKeyExW(HKEY_CURRENT_USER, commands[i], 0, KEY_QUERY_VALUE | KEY_SET_VALUE, &key);
        if (status == ERROR_FILE_NOT_FOUND) continue;
        if (status != ERROR_SUCCESS) { okay = false; continue; }
        std::wstring command, delegate;
        bool owned = RegistryText(key, L"", command) && Equal(command, Expected(state,i));
        if (owned) {
            bool ownsDelegate = RegistryText(key,L"DelegateExecute",delegate) && delegate.empty();
            bool done = !ownsDelegate || RestoreValue(key,L"DelegateExecute",state.entries[i].delegate);
            if (done && !RestoreValue(key,L"",state.entries[i].command)) {
                // Keep the ownership marker retryable if the command could not be restored.
                if (ownsDelegate) RestoreValue(key,L"DelegateExecute",Value{REG_SZ,L""});
                done = false;
            }
            okay = done && okay;
        }
        RegCloseKey(key);
        // Keep empty keys: deleting a key could destroy a concurrent third-party write.
    }
    SHChangeNotify(SHCNE_ASSOCCHANGED, SHCNF_IDLIST, nullptr, nullptr);
    return okay;
}
bool StartCleanup(const std::filesystem::path& directory, const std::wstring& family) {
    FILETIME created{}, exited{}, kernel{}, user{};
    if (!GetProcessTimes(GetCurrentProcess(), &created, &exited, &kernel, &user)) return false;
    ULARGE_INTEGER stamp{}; stamp.LowPart = created.dwLowDateTime; stamp.HighPart = created.dwHighDateTime;
    wchar_t system[32768]{};
    if (!GetSystemDirectoryW(system,32768)) return false;
    auto powershell = std::filesystem::path(system) / L"WindowsPowerShell\\v1.0\\powershell.exe";
    std::wstring command = Quote(powershell.wstring()) + L" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File " +
        Quote((directory / L"Cleanup-FolderLauncher.ps1").wstring()) + L" -ParentProcessId " + std::to_wstring(GetCurrentProcessId()) +
        L" -ParentCreationTime " + std::to_wstring(stamp.QuadPart) + L" -PackageFamily " + Quote(family);
    STARTUPINFOW startup{}; startup.cb = sizeof(startup); PROCESS_INFORMATION process{};
    if (!CreateProcessW(powershell.c_str(), command.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW, nullptr, nullptr, &startup, &process)) return false;
    CloseHandle(process.hThread); CloseHandle(process.hProcess); return true;
}
void Explorer(const std::wstring& path) {
    wchar_t windows[MAX_PATH]{}; GetWindowsDirectoryW(windows, MAX_PATH);
    std::wstring exe = std::wstring(windows) + L"\\explorer.exe";
    std::wstring args = L"/n,/e," + Quote(path.empty() ? L"::{20D04FE0-3AEA-1069-A2D8-08002B30309D}" : path);
    // Guard a reentrant Shell dispatch while the explicit Explorer invocation is in progress.
    std::wstring normalized = path;
    if (!normalized.empty()) CharLowerBuffW(normalized.data(), static_cast<DWORD>(normalized.size()));
    std::wstring guardName = L"Local\\DirTrail.FolderFallback." + std::to_wstring(std::hash<std::wstring>{}(normalized));
    HANDLE guard = CreateMutexW(nullptr, FALSE, guardName.c_str());
    if (guard && GetLastError() == ERROR_ALREADY_EXISTS) { CloseHandle(guard); return; }
    SHELLEXECUTEINFOW launch{};
    launch.cbSize = sizeof(launch); launch.fMask = SEE_MASK_NOASYNC;
    if (Equal(path,L"shell:RecycleBinFolder") || Equal(path,L"::{645FF040-5081-101B-9F08-00AA002F954E}") ||
        Equal(path,L"shell:::{645FF040-5081-101B-9F08-00AA002F954E}")) {
        launch.lpVerb = L"opennewwindow"; launch.lpFile = L"shell:RecycleBinFolder";
        launch.nShow = SW_SHOWNORMAL;
        if (ShellExecuteExW(&launch)) { if (guard) CloseHandle(guard); return; }
    }
    launch.lpVerb = L"open"; launch.lpFile = exe.c_str(); launch.lpParameters = args.c_str();
    launch.nShow = SW_SHOWNORMAL;
    ShellExecuteExW(&launch);
    if (guard) CloseHandle(guard);
}

bool FileSystemPath(const std::wstring& path) {
    return (path.size() >= 3 && path[1] == L':' && (path[2] == L'\\' || path[2] == L'/')) ||
        path.rfind(L"\\\\", 0) == 0;
}

std::wstring ResolveFolder(const std::wstring& path) {
    if (FileSystemPath(path)) return path;
    if (Equal(path,L"::{645FF040-5081-101B-9F08-00AA002F954E}") ||
        Equal(path,L"shell:::{645FF040-5081-101B-9F08-00AA002F954E}") ||
        Equal(path,L"shell:RecycleBinFolder")) return L"--recycle";
    IShellItem* item = nullptr;
    std::wstring result;
    if (SUCCEEDED(SHCreateItemFromParsingName(path.c_str(), nullptr, IID_PPV_ARGS(&item)))) {
        PWSTR name = nullptr;
        if (SUCCEEDED(item->GetDisplayName(SIGDN_FILESYSPATH, &name))) {
            result = name;
            CoTaskMemFree(name);
        }
        item->Release();
    }
    return result;
}

void PumpUntil(ULONGLONG deadline) {
    MSG msg{};
    while (GetTickCount64() < deadline) {
        while (GetTickCount64() < deadline && PeekMessageW(&msg, nullptr, 0, 0, PM_REMOVE)) {
            if (msg.message == WM_QUIT) return;
            TranslateMessage(&msg); DispatchMessageW(&msg);
        }
        ULONGLONG now = GetTickCount64();
        if (now >= deadline) break;
        MsgWaitForMultipleObjectsEx(0, nullptr, static_cast<DWORD>(deadline-now), QS_ALLINPUT, MWMO_INPUTAVAILABLE);
    }
}

HRESULT Activate(const State& state, const std::wstring& parameters) {
    IApplicationActivationManager* manager = nullptr;
    HRESULT hr = CoCreateInstance(CLSID_ApplicationActivationManager, nullptr, CLSCTX_LOCAL_SERVER, IID_PPV_ARGS(&manager));
    if (SUCCEEDED(hr)) {
        CoAllowSetForegroundWindow(manager, nullptr);
        DWORD process = 0;
        hr = manager->ActivateApplication(state.app.c_str(), parameters.c_str(), AO_NOERRORUI, &process);
        if (SUCCEEDED(hr)) AllowSetForegroundWindow(process);
        manager->Release();
    }
    return hr;
}

HRESULT OpenFolder(const State& state, const std::wstring& target, std::ofstream& log) {
    if (target == L"--recycle") return Activate(state, target);
    GUID guid{}; wchar_t id[40]{};
    if (FAILED(CoCreateGuid(&guid)) || !StringFromGUID2(guid, id, _countof(id)))
        return Activate(state, L"--open " + Quote(target));
    std::wstring base = L"--open " + Quote(target) + L" --request " + Quote(id);
    // Windows can produce different absolute PIDLs for the same filesystem path.
    // Register each distinct identity so either kind of caller can find its window.
    using Pidl = std::unique_ptr<std::remove_pointer_t<PIDLIST_ABSOLUTE>, decltype(&CoTaskMemFree)>;
    PIDLIST_ABSOLUTE raw = nullptr;
    HRESULT parsed = SHParseDisplayName(target.c_str(), nullptr, &raw, 0, nullptr);
    Pidl shellPidl(raw, &CoTaskMemFree);
    std::wstring name = target;
    IShellFolder* desktop = nullptr;
    HRESULT desktopParsed = SHGetDesktopFolder(&desktop);
    raw = nullptr;
    if (SUCCEEDED(desktopParsed)) {
        desktopParsed = desktop->ParseDisplayName(nullptr, nullptr, name.data(), nullptr, &raw, nullptr);
        desktop->Release();
    }
    Pidl desktopPidl(raw, &CoTaskMemFree);
    bool same = SUCCEEDED(parsed) && SUCCEEDED(desktopParsed) && shellPidl && desktopPidl &&
        ILIsEqual(shellPidl.get(), desktopPidl.get());
    log << "request=" << std::filesystem::path(id).string() << " pidl-shparse=" << std::hex << parsed
        << " pidl-desktop=" << desktopParsed << " equal=" << same << "\n";

    // Each registration owns its own PIDL, hidden HWND and cookies, but selections
    // from either proxy belong to the same external request.
    auto selected = std::make_shared<std::vector<std::wstring>>();
    auto releaseProxy = [](OpenInFolder* proxy) { proxy->RevokeShellWindow(); proxy->Release(); };
    using Proxy = std::unique_ptr<OpenInFolder, decltype(releaseProxy)>;
    std::vector<Proxy> proxies;
    proxies.reserve(2);
    auto registerPidl = [&](Pidl& pidl, const char* source) {
        if (!pidl) return;
        Proxy proxy(new OpenInFolder(selected), releaseProxy);
        HRESULT registered = proxy->RegisterFolder(pidl.release());
        log << "request=" << std::filesystem::path(id).string() << " shell-registration=" << std::hex << registered
            << " source=" << source << "\n";
        if (SUCCEEDED(registered)) proxies.push_back(std::move(proxy));
    };
    if (SUCCEEDED(parsed)) registerPidl(shellPidl, "shparse");
    if (SUCCEEDED(desktopParsed) && (!same || proxies.empty())) registerPidl(desktopPidl, "desktop");
    if (proxies.empty()) return Activate(state, base);
    // Open immediately so normal folder
    // activation has no intentional wait; send any late selections to the same tab.
    ULONGLONG start = GetTickCount64();
    auto send = [&](const std::vector<std::wstring>& selection, bool update) {
        std::wstring parameters = base + (update ? L" --selection-update" : L"");
        size_t included = 0;
        for (const auto& item : selection) {
            auto arg = L" --select " + Quote(item);
            if (parameters.size() + arg.size() > 30000) break;
            parameters += arg; ++included;
        }
        log << "request=" << std::filesystem::path(id).string() << " selection=" << included << "/" << selection.size() << " update=" << update << " elapsed-ms=" << std::dec << GetTickCount64()-start << "\n";
        return Activate(state, parameters);
    };
    auto initial = *selected;
    HRESULT hr = send(initial, false);
    if (SUCCEEDED(hr)) {
        PumpUntil(start + 3000);
        auto latest = *selected;
        if (latest != initial) {
            HRESULT late = send(latest, true);
            if (FAILED(late)) log << "late activation failed=" << std::hex << late << "\n";
        }
    }
    return hr;
}

}
int WINAPI wWinMain(HINSTANCE, HINSTANCE, PWSTR, int) {
    int count = 0; auto args = CommandLineToArgvW(GetCommandLineW(), &count);
    std::wstring path;

    if (args && count == 3 && std::wstring(args[1]) == L"--open") path = args[2];
    if (args) LocalFree(args);
    if (path.empty()) return 2;
    wchar_t module[32768]{};
    if (!GetModuleFileNameW(nullptr, module, 32768)) return 2;
    auto directory = std::filesystem::path(module).parent_path();
    try {
        std::ifstream in(directory / L"recovery.bin", std::ios::binary);
        State state = Read(in); in.close();
        if (!Equal(state.command, state.modern ? std::wstring(module) : Quote(module) + L" --open \"%1\"")) throw std::runtime_error("Launcher identity mismatch");
        UINT32 packages = 0, length = 0;
        LONG status = GetPackagesByPackageFamily(state.family.c_str(), &packages, nullptr, &length, nullptr);
        if (status == ERROR_SUCCESS && packages == 0) {
            if (Recover(state)) {
                std::ofstream log(directory / L"launcher.log", std::ios::app);
                log << "Folder registration restored after uninstall.\n";
                if (!StartCleanup(directory,state.family)) log << "Could not start cleanup. Files retained.\n";
            } else MessageBoxW(nullptr, (PRIMARYLANGID(GetUserDefaultUILanguage()) == LANG_JAPANESE ? L"フォルダーの起動設定を完全に復元できませんでした。復旧情報は保持しています。" : L"Could not fully restore folder opening settings. Recovery information has been preserved."), L"DirTrail", MB_OK | MB_ICONWARNING);
        } else if (status == ERROR_INSUFFICIENT_BUFFER || (status == ERROR_SUCCESS && packages > 0)) {
            HRESULT initialized = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
            HRESULT hr = initialized;
            if (SUCCEEDED(initialized)) {
                std::wstring target = ResolveFolder(path);
                if (!target.empty()) {
                    std::ofstream log(directory / L"launcher.log", std::ios::app);
                    hr = OpenFolder(state, target, log);
                } else hr = E_NOTIMPL;
                CoUninitialize();
            }
            if (SUCCEEDED(hr)) return 0;
            std::ofstream log(directory / L"launcher.log", std::ios::app);
            log << "Activation failed: " << std::hex << hr << "\n";
            // An activation error is not proof of uninstall. Preserve the registration.
        }
    } catch (const std::exception&) {
        MessageBoxW(nullptr, (PRIMARYLANGID(GetUserDefaultUILanguage()) == LANG_JAPANESE ? L"フォルダー起動用の復旧情報を読み取れませんでした。登録は変更せずExplorerを開きます。" : L"Could not read folder launch recovery information. Opening Explorer without changing the registration."), L"DirTrail", MB_OK | MB_ICONWARNING);
    }
    Explorer(path);
    return 0;
}
