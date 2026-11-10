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

namespace {
const wchar_t* rootKey = L"Software\\Classes\\Directory\\shell";
const wchar_t* commands[] = { L"Software\\Classes\\Directory\\shell\\open\\command", L"Software\\Classes\\Directory\\shell\\explore\\command" };
struct Value { DWORD type; std::wstring text; };
struct Entry { bool existed; Value command, delegate; };
struct State { std::wstring family, app, command; Value previous; Entry entries[2]; };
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
    if (Number(in) != 0x31525444) throw std::runtime_error("Unknown recovery format");
    State s; s.family = Text(in); s.app = Text(in); s.command = Text(in); s.previous = ReadValue(in);
    for (auto& e : s.entries) { DWORD present = Number(in); if (present > 1) throw std::runtime_error("Invalid key flag"); e.existed = present != 0; e.command = ReadValue(in); e.delegate = ReadValue(in); }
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
bool Recover(const State& state) {
    bool okay = true;
    // Restore the default verb while the original ownership can still be verified.
    HKEY open = nullptr;
    if (RegOpenKeyExW(HKEY_CURRENT_USER, commands[0], 0, KEY_QUERY_VALUE, &open) == ERROR_SUCCESS) {
        std::wstring command, delegate;
        bool owned = RegistryText(open,L"",command) && Equal(command,state.command) && RegistryText(open,L"DelegateExecute",delegate) && delegate.empty();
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
    for (size_t i = 0; i < 2; ++i) {
        HKEY key = nullptr;
        auto status = RegOpenKeyExW(HKEY_CURRENT_USER, commands[i], 0, KEY_QUERY_VALUE | KEY_SET_VALUE, &key);
        if (status == ERROR_FILE_NOT_FOUND) continue;
        if (status != ERROR_SUCCESS) { okay = false; continue; }
        std::wstring command, delegate;
        bool owned = RegistryText(key, L"", command) && Equal(command, state.command) && RegistryText(key, L"DelegateExecute", delegate) && delegate.empty();
        if (owned) {
            bool done = RestoreValue(key,L"DelegateExecute",state.entries[i].delegate);
            if (done && !RestoreValue(key,L"",state.entries[i].command)) {
                // Keep the ownership marker retryable if the command could not be restored.
                RestoreValue(key,L"DelegateExecute",Value{REG_SZ,L""});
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
    std::wstring args = L"/n,/e," + Quote(path);
    ShellExecuteW(nullptr, L"open", exe.c_str(), args.c_str(), nullptr, SW_SHOWNORMAL);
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
        if (!Equal(state.command, L"\"" + std::wstring(module) + L"\" --open \"%1\"")) throw std::runtime_error("Launcher identity mismatch");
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
            IApplicationActivationManager* manager = nullptr;
            HRESULT hr = CoCreateInstance(CLSID_ApplicationActivationManager, nullptr, CLSCTX_LOCAL_SERVER, IID_PPV_ARGS(&manager));
            if (SUCCEEDED(hr)) {
                CoAllowSetForegroundWindow(manager, nullptr);
                DWORD process = 0;
                std::wstring parameters = L"--open " + Quote(path);
                hr = manager->ActivateApplication(state.app.c_str(), parameters.c_str(), AO_NOERRORUI, &process);
                if (SUCCEEDED(hr)) AllowSetForegroundWindow(process);
                manager->Release();
            }
            if (SUCCEEDED(initialized)) CoUninitialize();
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
