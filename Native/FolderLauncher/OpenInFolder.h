/* Adapted from Files.App.Launcher/OpenInFolder.cpp and .h (MIT).
MIT License

Copyright (c) 2018 - present Files Community

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

*/
#pragma once
#include <atomic>
#include <exdisp.h>
#include <servprov.h>
#include <propvarutil.h>
#include <algorithm>
#include <memory>
#pragma comment(lib, "oleaut32.lib")
#pragma comment(lib, "propsys.lib")
#pragma comment(lib, "uuid.lib")
#define RETURN_HR_IF_NULL(hr, ptr) if (!(ptr)) return (hr)
class OpenInFolder final : public IWebBrowserApp, public IServiceProvider, public IShellView
{
	std::atomic<ULONG> m_referenceCount{ 1 };
	HWND m_hwnd = NULL;
	IShellWindows* m_shellWindows = nullptr;
    PIDLIST_ABSOLUTE m_folderPidl = nullptr;
    long m_pendingCookie = 0, m_shellWindowCookie = 0;
    bool m_isPendingRegistered = false, m_isRegistered = false;
    std::shared_ptr<std::vector<std::wstring>> m_selected;
public:
	explicit OpenInFolder(std::shared_ptr<std::vector<std::wstring>> selected);
	~OpenInFolder();

	// IUnknown
	HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void** ppvObject) override;
	ULONG STDMETHODCALLTYPE AddRef() override;
	ULONG STDMETHODCALLTYPE Release() override;

	// IDispatch
	HRESULT STDMETHODCALLTYPE GetTypeInfoCount(UINT* pctinfo) override;
	HRESULT STDMETHODCALLTYPE GetTypeInfo(UINT iTInfo, LCID lcid, ITypeInfo** ppTInfo) override;
	HRESULT STDMETHODCALLTYPE GetIDsOfNames(REFIID riid, LPOLESTR* rgszNames, UINT cNames, LCID lcid, DISPID* rgDispId) override;
	HRESULT STDMETHODCALLTYPE Invoke(DISPID dispIdMember, REFIID riid, LCID lcid, WORD wFlags, DISPPARAMS* pDispParams, VARIANT* pVarResult, EXCEPINFO* pExcepInfo, UINT* puArgErr) override;

	// IWebBrowserApp
	HRESULT STDMETHODCALLTYPE GoBack() override;
	HRESULT STDMETHODCALLTYPE GoForward() override;
	HRESULT STDMETHODCALLTYPE GoHome() override;
	HRESULT STDMETHODCALLTYPE GoSearch() override;
	HRESULT STDMETHODCALLTYPE Navigate(BSTR url, VARIANT* flags, VARIANT* targetFrameName, VARIANT* postData, VARIANT* headers) override;
	HRESULT STDMETHODCALLTYPE Refresh2(VARIANT* level) override;
	HRESULT STDMETHODCALLTYPE Stop() override;
	HRESULT STDMETHODCALLTYPE get_Application(IDispatch** ppDisp) override;
	HRESULT STDMETHODCALLTYPE get_Parent(IDispatch** ppDisp) override;
	HRESULT STDMETHODCALLTYPE get_Container(IDispatch** ppDisp) override;
	HRESULT STDMETHODCALLTYPE get_Document(IDispatch** ppDisp) override;
	HRESULT STDMETHODCALLTYPE get_TopLevelContainer(VARIANT_BOOL* pBool) override;
	HRESULT STDMETHODCALLTYPE get_Type(BSTR* type) override;
	HRESULT STDMETHODCALLTYPE get_Left(long* value) override;
	HRESULT STDMETHODCALLTYPE put_Left(long value) override;
	HRESULT STDMETHODCALLTYPE get_Top(long* value) override;
	HRESULT STDMETHODCALLTYPE put_Top(long value) override;
	HRESULT STDMETHODCALLTYPE get_Width(long* value) override;
	HRESULT STDMETHODCALLTYPE put_Width(long value) override;
	HRESULT STDMETHODCALLTYPE get_Height(long* value) override;
	HRESULT STDMETHODCALLTYPE put_Height(long value) override;
	HRESULT STDMETHODCALLTYPE get_LocationName(BSTR* locationName) override;
	HRESULT STDMETHODCALLTYPE get_LocationURL(BSTR* locationUrl) override;
	HRESULT STDMETHODCALLTYPE get_Busy(VARIANT_BOOL* pBool) override;
	HRESULT STDMETHODCALLTYPE Quit() override;
	HRESULT STDMETHODCALLTYPE ClientToWindow(int* width, int* height) override;
	HRESULT STDMETHODCALLTYPE PutProperty(BSTR property, VARIANT value) override;
	HRESULT STDMETHODCALLTYPE GetProperty(BSTR property, VARIANT* value) override;
	HRESULT STDMETHODCALLTYPE get_Name(BSTR* name) override;
	HRESULT STDMETHODCALLTYPE get_HWND(SHANDLE_PTR* hwnd) override;
	HRESULT STDMETHODCALLTYPE get_FullName(BSTR* fullName) override;
	HRESULT STDMETHODCALLTYPE get_Path(BSTR* path) override;
	HRESULT STDMETHODCALLTYPE get_Visible(VARIANT_BOOL* value) override;
	HRESULT STDMETHODCALLTYPE put_Visible(VARIANT_BOOL value) override;
	HRESULT STDMETHODCALLTYPE get_StatusBar(VARIANT_BOOL* value) override;
	HRESULT STDMETHODCALLTYPE put_StatusBar(VARIANT_BOOL value) override;
	HRESULT STDMETHODCALLTYPE get_StatusText(BSTR* statusText) override;
	HRESULT STDMETHODCALLTYPE put_StatusText(BSTR statusText) override;
	HRESULT STDMETHODCALLTYPE get_ToolBar(int* value) override;
	HRESULT STDMETHODCALLTYPE put_ToolBar(int value) override;
	HRESULT STDMETHODCALLTYPE get_MenuBar(VARIANT_BOOL* value) override;
	HRESULT STDMETHODCALLTYPE put_MenuBar(VARIANT_BOOL value) override;
	HRESULT STDMETHODCALLTYPE get_FullScreen(VARIANT_BOOL* value) override;
	HRESULT STDMETHODCALLTYPE put_FullScreen(VARIANT_BOOL value) override;

	// IServiceProvider
	HRESULT STDMETHODCALLTYPE QueryService(REFGUID guidService, REFIID riid, void** ppvObject) override;

	// IOleWindow
	HRESULT STDMETHODCALLTYPE GetWindow(HWND* phwnd) override;
	HRESULT STDMETHODCALLTYPE ContextSensitiveHelp(BOOL fEnterMode) override;

	// IShellView
	HRESULT STDMETHODCALLTYPE TranslateAccelerator(MSG* pmsg) override;
	HRESULT STDMETHODCALLTYPE EnableModeless(BOOL fEnable) override;
	HRESULT STDMETHODCALLTYPE UIActivate(UINT uState) override;
	HRESULT STDMETHODCALLTYPE Refresh() override;
	HRESULT STDMETHODCALLTYPE CreateViewWindow(IShellView* psvPrevious, LPCFOLDERSETTINGS pfs, IShellBrowser* psb, RECT* prcView, HWND* phWnd) override;
	HRESULT STDMETHODCALLTYPE DestroyViewWindow() override;
	HRESULT STDMETHODCALLTYPE GetCurrentInfo(LPFOLDERSETTINGS pfs) override;
	HRESULT STDMETHODCALLTYPE AddPropertySheetPages(DWORD dwReserved, LPFNSVADDPROPSHEETPAGE pfn, LPARAM lparam) override;
	HRESULT STDMETHODCALLTYPE SaveViewState() override;
	HRESULT STDMETHODCALLTYPE SelectItem(PCUITEMID_CHILD pidlItem, SVSIF uFlags) override;
	HRESULT STDMETHODCALLTYPE GetItemObject(UINT uItem, REFIID riid, void** ppv) override;

    // Takes ownership of the supplied absolute PIDL (including on failure).
    HRESULT RegisterFolder(PIDLIST_ABSOLUTE pidl);
    void RevokeShellWindow();
};
HRESULT STDMETHODCALLTYPE OpenInFolder::QueryInterface(REFIID riid, void** ppvObject)
{
	RETURN_HR_IF_NULL(E_POINTER, ppvObject);
	*ppvObject = nullptr;

	if (riid == IID_IUnknown || riid == IID_IDispatch || riid == IID_IWebBrowser || riid == IID_IWebBrowserApp)
		*ppvObject = static_cast<IWebBrowserApp*>(this);
	else if (riid == IID_IServiceProvider)
		*ppvObject = static_cast<IServiceProvider*>(this);
	else if (riid == IID_IShellView || riid == IID_IOleWindow)
		*ppvObject = static_cast<IShellView*>(this);
	else
		return E_NOINTERFACE;

	AddRef();
	return S_OK;
}

ULONG STDMETHODCALLTYPE OpenInFolder::AddRef()
{
	return ++m_referenceCount;
}

ULONG STDMETHODCALLTYPE OpenInFolder::Release()
{
	ULONG referenceCount = --m_referenceCount;
	if (!referenceCount)
		delete this;

	return referenceCount;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::GetTypeInfoCount(UINT* pctinfo)
{
	RETURN_HR_IF_NULL(E_POINTER, pctinfo);
	*pctinfo = 0;
	return S_OK;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::GetTypeInfo(UINT, LCID, ITypeInfo** ppTInfo)
{
	if (ppTInfo)
		*ppTInfo = nullptr;

	return E_NOTIMPL;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::GetIDsOfNames(REFIID, LPOLESTR*, UINT, LCID, DISPID*)
{
	return DISP_E_UNKNOWNNAME;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::Invoke(DISPID, REFIID, LCID, WORD, DISPPARAMS*, VARIANT*, EXCEPINFO*, UINT*)
{
	return DISP_E_MEMBERNOTFOUND;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::GoBack()
{
	return E_NOTIMPL;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::GoForward()
{
	return E_NOTIMPL;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::GoHome()
{
	return E_NOTIMPL;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::GoSearch()
{
	return E_NOTIMPL;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::Navigate(BSTR, VARIANT*, VARIANT*, VARIANT*, VARIANT*)
{
	return E_NOTIMPL;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::Refresh2(VARIANT*)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::Stop()
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::get_Application(IDispatch** ppDisp)
{
	RETURN_HR_IF_NULL(E_POINTER, ppDisp);
	*ppDisp = static_cast<IWebBrowserApp*>(this);
	AddRef();
	return S_OK;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::get_Parent(IDispatch** ppDisp)
{
	return get_Application(ppDisp);
}

HRESULT STDMETHODCALLTYPE OpenInFolder::get_Container(IDispatch** ppDisp)
{
	return get_Application(ppDisp);
}

HRESULT STDMETHODCALLTYPE OpenInFolder::get_Document(IDispatch** ppDisp)
{
	return get_Application(ppDisp);
}

HRESULT STDMETHODCALLTYPE OpenInFolder::get_TopLevelContainer(VARIANT_BOOL* pBool)
{
	RETURN_HR_IF_NULL(E_POINTER, pBool);
	*pBool = VARIANT_TRUE;
	return S_OK;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::get_Type(BSTR* type)
{
	RETURN_HR_IF_NULL(E_POINTER, type);
	*type = SysAllocString(L"DirTrail");
	return *type ? S_OK : E_OUTOFMEMORY;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::get_Left(long* value)
{
	RETURN_HR_IF_NULL(E_POINTER, value);
	*value = 0;
	return S_OK;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::put_Left(long)
{
	return E_NOTIMPL;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::get_Top(long* value)
{
	return get_Left(value);
}

HRESULT STDMETHODCALLTYPE OpenInFolder::put_Top(long)
{
	return E_NOTIMPL;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::get_Width(long* value)
{
	return get_Left(value);
}

HRESULT STDMETHODCALLTYPE OpenInFolder::put_Width(long)
{
	return E_NOTIMPL;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::get_Height(long* value)
{
	return get_Left(value);
}

HRESULT STDMETHODCALLTYPE OpenInFolder::put_Height(long)
{
	return E_NOTIMPL;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::get_LocationName(BSTR* locationName)
{
	RETURN_HR_IF_NULL(E_POINTER, locationName);
	*locationName = SysAllocString(L"");
	return *locationName ? S_OK : E_OUTOFMEMORY;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::get_LocationURL(BSTR* locationUrl)
{
	return get_LocationName(locationUrl);
}

HRESULT STDMETHODCALLTYPE OpenInFolder::get_Busy(VARIANT_BOOL* pBool)
{
	RETURN_HR_IF_NULL(E_POINTER, pBool);
	*pBool = VARIANT_FALSE;
	return S_OK;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::Quit()
{
	// The proxy lifetime is controlled by the launcher.
	return S_OK;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::ClientToWindow(int* width, int* height)
{
	return width && height ? S_OK : E_POINTER;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::PutProperty(BSTR, VARIANT)
{
	return E_NOTIMPL;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::GetProperty(BSTR, VARIANT* value)
{
	RETURN_HR_IF_NULL(E_POINTER, value);
	VariantInit(value);
	return E_NOTIMPL;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::get_Name(BSTR* name)
{
	return get_Type(name);
}

HRESULT STDMETHODCALLTYPE OpenInFolder::get_HWND(SHANDLE_PTR* hwnd)
{
	RETURN_HR_IF_NULL(E_POINTER, hwnd);
	*hwnd = reinterpret_cast<SHANDLE_PTR>(m_hwnd);
	return S_OK;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::get_FullName(BSTR* fullName)
{
	RETURN_HR_IF_NULL(E_POINTER, fullName);
	wchar_t modulePath[MAX_PATH];
	if (!GetModuleFileNameW(nullptr, modulePath, _countof(modulePath)))
		return HRESULT_FROM_WIN32(GetLastError());

	*fullName = SysAllocString(modulePath);
	return *fullName ? S_OK : E_OUTOFMEMORY;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::get_Path(BSTR* path)
{
	return get_FullName(path);
}

HRESULT STDMETHODCALLTYPE OpenInFolder::get_Visible(VARIANT_BOOL* value)
{
	RETURN_HR_IF_NULL(E_POINTER, value);
	*value = VARIANT_FALSE;
	return S_OK;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::put_Visible(VARIANT_BOOL)
{
	return E_NOTIMPL;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::get_StatusBar(VARIANT_BOOL* value)
{
	return get_Visible(value);
}

HRESULT STDMETHODCALLTYPE OpenInFolder::put_StatusBar(VARIANT_BOOL)
{
	return E_NOTIMPL;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::get_StatusText(BSTR* statusText)
{
	return get_LocationName(statusText);
}

HRESULT STDMETHODCALLTYPE OpenInFolder::put_StatusText(BSTR)
{
	return E_NOTIMPL;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::get_ToolBar(int* value)
{
	RETURN_HR_IF_NULL(E_POINTER, value);
	*value = 0;
	return S_OK;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::put_ToolBar(int)
{
	return E_NOTIMPL;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::get_MenuBar(VARIANT_BOOL* value)
{
	return get_Visible(value);
}

HRESULT STDMETHODCALLTYPE OpenInFolder::put_MenuBar(VARIANT_BOOL)
{
	return E_NOTIMPL;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::get_FullScreen(VARIANT_BOOL* value)
{
	return get_Visible(value);
}

HRESULT STDMETHODCALLTYPE OpenInFolder::put_FullScreen(VARIANT_BOOL)
{
	return E_NOTIMPL;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::QueryService(REFGUID, REFIID riid, void** ppvObject)
{
	RETURN_HR_IF_NULL(E_POINTER, ppvObject);
	*ppvObject = nullptr;
	return QueryInterface(riid, ppvObject);
}

HRESULT STDMETHODCALLTYPE OpenInFolder::GetWindow(HWND* phwnd)
{
	RETURN_HR_IF_NULL(E_POINTER, phwnd);
	*phwnd = m_hwnd;
	return m_hwnd ? S_OK : E_FAIL;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::ContextSensitiveHelp(BOOL)
{
	return E_NOTIMPL;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::TranslateAccelerator(MSG*)
{
	return E_NOTIMPL;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::EnableModeless(BOOL)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::UIActivate(UINT)
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::Refresh()
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::CreateViewWindow(IShellView*, LPCFOLDERSETTINGS, IShellBrowser*, RECT*, HWND* phWnd)
{
	if (phWnd)
		*phWnd = NULL;

	return E_NOTIMPL;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::DestroyViewWindow()
{
	return S_OK;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::GetCurrentInfo(LPFOLDERSETTINGS pfs)
{
	RETURN_HR_IF_NULL(E_POINTER, pfs);
	*pfs = {};
	return S_OK;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::AddPropertySheetPages(DWORD, LPFNSVADDPROPSHEETPAGE, LPARAM)
{
	return E_NOTIMPL;
}

HRESULT STDMETHODCALLTYPE OpenInFolder::SaveViewState()
{
	return S_OK;
}


OpenInFolder::OpenInFolder(std::shared_ptr<std::vector<std::wstring>> selected) : m_selected(selected) {}
OpenInFolder::~OpenInFolder() {
    RevokeShellWindow();
    if (m_hwnd) DestroyWindow(m_hwnd);
    if (m_folderPidl) CoTaskMemFree(m_folderPidl);
    if (m_shellWindows) m_shellWindows->Release();
}
HRESULT OpenInFolder::RegisterFolder(PIDLIST_ABSOLUTE pidl) {
    m_folderPidl = pidl;
    if (!m_folderPidl) return E_INVALIDARG;
    HRESULT hr = CoCreateInstance(CLSID_ShellWindows, nullptr, CLSCTX_ALL, IID_PPV_ARGS(&m_shellWindows));
    if (FAILED(hr)) return hr;
    // Invisible top-level window: ShellWindows needs a real HWND, not the WinUI window.
    m_hwnd = CreateWindowExW(WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE, L"STATIC", L"DirTrail Shell selection",
        WS_POPUP, 0, 0, 0, 0, nullptr, nullptr, GetModuleHandleW(nullptr), nullptr);
    if (!m_hwnd) return HRESULT_FROM_WIN32(GetLastError());
    VARIANT location{}, empty{};
    hr = InitVariantFromBuffer(m_folderPidl, ILGetSize(m_folderPidl), &location);
    if (SUCCEEDED(hr)) {
        hr = m_shellWindows->RegisterPending(GetCurrentThreadId(), &location, &empty, SWC_BROWSER, &m_pendingCookie);
        m_isPendingRegistered = SUCCEEDED(hr);
        if (SUCCEEDED(hr)) {
            hr = m_shellWindows->Register(static_cast<IDispatch*>(this), HandleToLong(m_hwnd), SWC_BROWSER, &m_shellWindowCookie);
            m_isRegistered = SUCCEEDED(hr);
            if (SUCCEEDED(hr)) hr = m_shellWindows->OnNavigate(m_shellWindowCookie, &location);
        }
    }
    VariantClear(&location);
    if (FAILED(hr)) RevokeShellWindow();
    return hr;
}
void OpenInFolder::RevokeShellWindow() {
    if (!m_shellWindows) return;
    if (m_isRegistered) { m_isRegistered = false; m_shellWindows->Revoke(m_shellWindowCookie); }
    if (m_isPendingRegistered) { m_isPendingRegistered = false; m_shellWindows->Revoke(m_pendingCookie); }
}
HRESULT STDMETHODCALLTYPE OpenInFolder::SelectItem(PCUITEMID_CHILD pidlItem, SVSIF flags) {
    if (flags & SVSI_DESELECTOTHERS) m_selected->clear();
    if (!pidlItem || !(flags & (SVSI_SELECT | SVSI_ENSUREVISIBLE | SVSI_FOCUSED))) return S_OK;
    if (!m_folderPidl) return E_UNEXPECTED;
    PIDLIST_ABSOLUTE absolute = ILCombine(m_folderPidl, pidlItem);
    if (!absolute) return E_OUTOFMEMORY;
    IShellItem* item = nullptr;
    HRESULT hr = SHCreateItemFromIDList(absolute, IID_PPV_ARGS(&item));
    CoTaskMemFree(absolute);
    if (SUCCEEDED(hr)) {
        PWSTR name = nullptr;
        hr = item->GetDisplayName(SIGDN_FILESYSPATH, &name);
        if (SUCCEEDED(hr)) {
            if (m_selected->size() < 1024 && std::find(m_selected->begin(), m_selected->end(), name) == m_selected->end())
                m_selected->emplace_back(name);
            CoTaskMemFree(name);
        }
        item->Release();
    }
    return hr;
}
HRESULT STDMETHODCALLTYPE OpenInFolder::GetItemObject(UINT, REFIID, void** ppv) {
    if (ppv) *ppv = nullptr;
    return E_NOINTERFACE;
}
#undef RETURN_HR_IF_NULL
