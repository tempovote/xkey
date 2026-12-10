//
//  XKeyWinHook.cpp
//  XKeyEngine (Windows native C++ DLL)
//
//  Win32 low-level keyboard/mouse hooks + atomic SendInput Unicode synthesis
//  wrapping the shared OpenKey/XKey C++ engine.
//

#include "XKeyEngineAPI.h"
#include "Engine.h"

#include <windows.h>
#include <algorithm>
#include <cstring>
#include <string>
#include <vector>

using namespace std;

// Engine configuration globals expected by Sources/Engine/*.cpp
int vLanguage = 1;
int vInputType = 0;
int vFreeMark = 0;
int vCodeTable = 0;
int vCheckSpelling = 1;
int vUseModernOrthography = 0;
int vQuickTelex = 0;
int vSwitchKeyStatus = XKEY_WIN_DEFAULT_SWITCH_STATUS;
int vRestoreIfWrongSpelling = 0;
int vFixRecommendBrowser = 1;
int vUseMacro = 1;
int vUseMacroInEnglishMode = 0;
int vAutoCapsMacro = 0;
int vSendKeyStepByStep = 0;
int vUseSmartSwitchKey = 1;
int vUpperCaseFirstChar = 0;
int vTempOffSpelling = 0;
int vAllowConsonantZFWJ = 0;
int vQuickStartConsonant = 0;
int vQuickEndConsonant = 0;
int vRememberCode = 1;
int vOtherLanguage = 1;
int vTempOffOpenKey = 0;

namespace {

constexpr ULONG_PTR kXKeyExtraInfo = 0x584B4559; // 'XKEY'

HMODULE g_hModule = nullptr;
HHOOK g_keyboardHook = nullptr;
HHOOK g_mouseHook = nullptr;
HWINEVENTHOOK g_foregroundHook = nullptr;

vKeyHookState* g_pData = nullptr;
bool g_initialized = false;
bool g_suspended = false;

XKeyStateChangedCallback g_onStateChanged = nullptr;
XKeyQuickConvertCallback g_onQuickConvert = nullptr;
XKeySmartSwitchDirtyCallback g_onSmartSwitchDirty = nullptr;

// Modifier hotkey tracking (for modifier-only shortcuts like Ctrl+Shift)
uint32_t g_lastModMask = 0;
bool g_hasUsedKeyWithMod = false;

// Active app cache for Smart Switch
HWND g_lastHwnd = nullptr;
string g_frontMostExe = "UnknownApp";

// Double-code backspace sync stack (VNI Windows / Unicode Compound)
struct SyncKeyArray {
    Uint16 data[128];
    size_t count = 0;
    void clear() { count = 0; }
    void push_back(Uint16 val) { if (count < 128) data[count++] = val; }
    Uint16 back() const { return count > 0 ? data[count - 1] : 0; }
    void pop_back() { if (count > 0) count--; }
    size_t size() const { return count; }
};
SyncKeyArray g_syncKey;

// Cached macro listing for indexed C API access
vector<string> g_macroTextCache;
vector<string> g_macroContentCache;

void refreshMacroCache() {
    vector<vector<Uint32>> keys;
    g_macroTextCache.clear();
    g_macroContentCache.clear();
    getAllMacro(keys, g_macroTextCache, g_macroContentCache);
}

bool isKeyDown(int vk) {
    return (GetAsyncKeyState(vk) & 0x8000) != 0;
}

bool isCapsLockOn() {
    return (GetKeyState(VK_CAPITAL) & 0x0001) != 0;
}

uint32_t currentModifierMask() {
    uint32_t mask = 0;
    if (isKeyDown(VK_CONTROL) || isKeyDown(VK_LCONTROL) || isKeyDown(VK_RCONTROL)) mask |= 0x100;
    if (isKeyDown(VK_MENU) || isKeyDown(VK_LMENU) || isKeyDown(VK_RMENU)) mask |= 0x200;
    if (isKeyDown(VK_LWIN) || isKeyDown(VK_RWIN)) mask |= 0x400;
    if (isKeyDown(VK_SHIFT) || isKeyDown(VK_LSHIFT) || isKeyDown(VK_RSHIFT)) mask |= 0x800;
    return mask;
}

bool isModifierVK(DWORD vk) {
    switch (vk) {
        case VK_SHIFT: case VK_LSHIFT: case VK_RSHIFT:
        case VK_CONTROL: case VK_LCONTROL: case VK_RCONTROL:
        case VK_MENU: case VK_LMENU: case VK_RMENU:
        case VK_LWIN: case VK_RWIN:
            return true;
        default:
            return false;
    }
}

bool checkHotKey(int hotKeyData, uint32_t modMask, DWORD vk, bool checkKeyCode) {
    if ((hotKeyData & (~0x8000)) == static_cast<int>(XKEY_WIN_EMPTY_HOTKEY)) {
        return false;
    }
    uint32_t expectedMods = static_cast<uint32_t>(hotKeyData) & 0x0F00u;
    if (expectedMods != modMask) {
        return false;
    }
    if (checkKeyCode) {
        if (static_cast<DWORD>(GET_SWITCH_KEY(hotKeyData)) != vk) {
            return false;
        }
    }
    return true;
}

string queryExeNameForWindow(HWND hwnd) {
    if (!hwnd) return "UnknownApp";
    DWORD pid = 0;
    GetWindowThreadProcessId(hwnd, &pid);
    if (pid == 0) return "UnknownApp";

    HANDLE hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
    if (!hProc) return "UnknownApp";

    wchar_t pathBuf[MAX_PATH * 2];
    DWORD size = static_cast<DWORD>(sizeof(pathBuf) / sizeof(wchar_t));
    string result = "UnknownApp";
    if (QueryFullProcessImageNameW(hProc, 0, pathBuf, &size) && size > 0) {
        wstring fullPath(pathBuf, size);
        size_t pos = fullPath.find_last_of(L"\\/");
        wstring exeW = (pos != wstring::npos) ? fullPath.substr(pos + 1) : fullPath;
        int utf8Len = WideCharToMultiByte(CP_UTF8, 0, exeW.c_str(), static_cast<int>(exeW.size()), nullptr, 0, nullptr, nullptr);
        if (utf8Len > 0) {
            result.resize(utf8Len);
            WideCharToMultiByte(CP_UTF8, 0, exeW.c_str(), static_cast<int>(exeW.size()), &result[0], utf8Len, nullptr, nullptr);
        }
    }
    CloseHandle(hProc);
    return result;
}

bool isCurrentKeyboardLayoutEnglish() {
    HWND hwnd = GetForegroundWindow();
    DWORD tid = hwnd ? GetWindowThreadProcessId(hwnd, nullptr) : 0;
    HKL hkl = GetKeyboardLayout(tid);
    WORD langId = LOWORD(reinterpret_cast<uintptr_t>(hkl));
    WORD primaryLang = PRIMARYLANGID(langId);
    // Allow English layouts (and neutral/unknown fallback)
    return primaryLang == LANG_ENGLISH || primaryLang == LANG_NEUTRAL;
}

void notifyStateChanged() {
    if (g_onStateChanged) {
        g_onStateChanged(vLanguage, vCodeTable);
    }
}

void notifySmartSwitchDirty() {
    if (g_onSmartSwitchDirty) {
        g_onSmartSwitchDirty();
    }
}

void handleActiveWindowChanged(HWND hwnd) {
    if (!hwnd || hwnd == g_lastHwnd) return;
    g_lastHwnd = hwnd;

    string exeName = queryExeNameForWindow(hwnd);
    if (exeName == g_frontMostExe) return;
    g_frontMostExe = exeName;

    // Avoid smart-switching on our own UI windows
    if (exeName == "XKeyApp.exe" || exeName == "XKey.exe") {
        return;
    }

    startNewSession();
    g_syncKey.clear();

    if (!vUseSmartSwitchKey && !vRememberCode) {
        return;
    }

    int status = getAppInputMethodStatus(g_frontMostExe, vLanguage | (vCodeTable << 1));
    bool changed = false;
    if (status == -1) {
        notifySmartSwitchDirty();
        return;
    }

    if (vUseSmartSwitchKey && (status & 0x01) != vLanguage) {
        vLanguage = status & 0x01;
        startNewSession();
        changed = true;
    }
    if (vRememberCode && (status >> 1) != vCodeTable) {
        vCodeTable = status >> 1;
        onTableCodeChange();
        changed = true;
    }
    if (changed) {
        notifyStateChanged();
    }
}

void switchLanguageFromHook() {
    vLanguage = (vLanguage == 0) ? 1 : 0;
    if (HAS_BEEP(vSwitchKeyStatus)) {
        MessageBeep(MB_OK);
    }
    startNewSession();
    g_syncKey.clear();
    if (vUseSmartSwitchKey && !g_frontMostExe.empty() && g_frontMostExe != "UnknownApp") {
        setAppInputMethodStatus(g_frontMostExe, vLanguage | (vCodeTable << 1));
        notifySmartSwitchDirty();
    }
    notifyStateChanged();
}

// --- Input Synthesis Helpers ---

void appendVirtualKey(vector<INPUT>& inputs, WORD vk, bool withShift = false) {
    if (withShift) {
        INPUT shiftDown = {};
        shiftDown.type = INPUT_KEYBOARD;
        shiftDown.ki.wVk = VK_SHIFT;
        shiftDown.ki.dwExtraInfo = kXKeyExtraInfo;
        inputs.push_back(shiftDown);
    }

    INPUT down = {};
    down.type = INPUT_KEYBOARD;
    down.ki.wVk = vk;
    down.ki.dwExtraInfo = kXKeyExtraInfo;
    inputs.push_back(down);

    INPUT up = {};
    up.type = INPUT_KEYBOARD;
    up.ki.wVk = vk;
    up.ki.dwFlags = KEYEVENTF_KEYUP;
    up.ki.dwExtraInfo = kXKeyExtraInfo;
    inputs.push_back(up);

    if (withShift) {
        INPUT shiftUp = {};
        shiftUp.type = INPUT_KEYBOARD;
        shiftUp.ki.wVk = VK_SHIFT;
        shiftUp.ki.dwFlags = KEYEVENTF_KEYUP;
        shiftUp.ki.dwExtraInfo = kXKeyExtraInfo;
        inputs.push_back(shiftUp);
    }
}

void appendUnicodeChar(vector<INPUT>& inputs, wchar_t ch) {
    INPUT down = {};
    down.type = INPUT_KEYBOARD;
    down.ki.wVk = 0;
    down.ki.wScan = ch;
    down.ki.dwFlags = KEYEVENTF_UNICODE;
    down.ki.dwExtraInfo = kXKeyExtraInfo;
    inputs.push_back(down);

    INPUT up = {};
    up.type = INPUT_KEYBOARD;
    up.ki.wVk = 0;
    up.ki.wScan = ch;
    up.ki.dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP;
    up.ki.dwExtraInfo = kXKeyExtraInfo;
    inputs.push_back(up);
}

void flushInputs(vector<INPUT>& inputs) {
    if (inputs.empty()) return;
    if (!vSendKeyStepByStep) {
        SendInput(static_cast<UINT>(inputs.size()), inputs.data(), sizeof(INPUT));
    } else {
        for (size_t i = 0; i < inputs.size(); i += 2) {
            UINT count = (i + 1 < inputs.size()) ? 2u : 1u;
            SendInput(count, &inputs[i], sizeof(INPUT));
            Sleep(1);
        }
    }
    inputs.clear();
}

void appendBackspace(vector<INPUT>& inputs) {
    appendVirtualKey(inputs, VK_BACK);
    if (IS_DOUBLE_CODE(vCodeTable)) {
        if (g_syncKey.back() > 1) {
            appendVirtualKey(inputs, VK_BACK);
        }
        g_syncKey.pop_back();
    }
}

void appendEncodedChar(vector<INPUT>& inputs, Uint32 data) {
    if (data & PURE_CHARACTER_MASK) {
        appendUnicodeChar(inputs, static_cast<wchar_t>(data & 0xFFFF));
        if (IS_DOUBLE_CODE(vCodeTable)) g_syncKey.push_back(1);
        return;
    }

    if (!(data & CHAR_CODE_MASK)) {
        Uint16 ch = keyCodeToCharacter(data);
        if (ch != 0) {
            appendUnicodeChar(inputs, static_cast<wchar_t>(ch));
        } else {
            appendVirtualKey(inputs, static_cast<WORD>(data & 0xFF), (data & CAPS_MASK) != 0);
        }
        if (IS_DOUBLE_CODE(vCodeTable)) g_syncKey.push_back(1);
        return;
    }

    Uint16 code = static_cast<Uint16>(data & 0xFFFF);
    if (vCodeTable == 0) {
        // Unicode precomposed
        appendUnicodeChar(inputs, static_cast<wchar_t>(code));
    } else if (vCodeTable == 1 || vCodeTable == 2 || vCodeTable == 4) {
        // 1-byte tables (TCVN3, VNI Windows, CP 1258)
        Uint8 lo = static_cast<Uint8>(LOBYTE(code));
        Uint8 hi = static_cast<Uint8>(HIBYTE(code));
        appendUnicodeChar(inputs, static_cast<wchar_t>(lo));
        if (hi > 32) {
            appendUnicodeChar(inputs, static_cast<wchar_t>(hi));
            if (vCodeTable == 2) g_syncKey.push_back(2);
        } else {
            if (vCodeTable == 2) g_syncKey.push_back(1);
        }
    } else if (vCodeTable == 3) {
        // Unicode Compound (decomposed)
        Uint16 markIdx = code >> 13;
        Uint16 baseChar = code & 0x1FFF;
        appendUnicodeChar(inputs, static_cast<wchar_t>(baseChar));
        if (markIdx > 0 && markIdx <= 5) {
            appendUnicodeChar(inputs, static_cast<wchar_t>(_unicodeCompoundMark[markIdx - 1]));
            g_syncKey.push_back(2);
        } else {
            g_syncKey.push_back(1);
        }
    }
}

void sendMacroResult(DWORD triggerVk, bool isShiftOrCaps) {
    vector<INPUT> inputs;
    inputs.reserve(64);

    if (vFixRecommendBrowser) {
        appendUnicodeChar(inputs, 0x202F);
        if (IS_DOUBLE_CODE(vCodeTable)) g_syncKey.push_back(1);
        g_pData->backspaceCount++;
    }

    for (int i = 0; i < g_pData->backspaceCount; ++i) {
        appendBackspace(inputs);
    }

    for (size_t i = 0; i < g_pData->macroData.size(); ++i) {
        appendEncodedChar(inputs, g_pData->macroData[i]);
    }

    // Re-send trigger key (space / enter / punctuation)
    Uint16 triggerChar = keyCodeToCharacter(triggerVk | (isShiftOrCaps ? CAPS_MASK : 0));
    if (triggerChar != 0 && triggerVk != VK_RETURN && triggerVk != VK_SPACE && triggerVk != VK_TAB) {
        appendUnicodeChar(inputs, static_cast<wchar_t>(triggerChar));
    } else {
        appendVirtualKey(inputs, static_cast<WORD>(triggerVk), isKeyDown(VK_SHIFT));
    }

    flushInputs(inputs);
}

void sendEngineResult(DWORD vk, bool isShiftOrCaps) {
    vector<INPUT> inputs;
    inputs.reserve(64);

    if (vFixRecommendBrowser && g_pData->extCode != 4) {
        appendUnicodeChar(inputs, 0x202F);
        if (IS_DOUBLE_CODE(vCodeTable)) g_syncKey.push_back(1);
        g_pData->backspaceCount++;
    }

    if (g_pData->backspaceCount > 0 && g_pData->backspaceCount < MAX_BUFF) {
        for (int i = 0; i < g_pData->backspaceCount; ++i) {
            appendBackspace(inputs);
        }
    }

    if (g_pData->newCharCount > 0 && g_pData->newCharCount <= MAX_BUFF) {
        for (int i = g_pData->newCharCount - 1; i >= 0; --i) {
            appendEncodedChar(inputs, g_pData->charData[i]);
        }
    }

    if (g_pData->code == vRestore || g_pData->code == vRestoreAndStartNewSession) {
        Uint16 restoreChar = keyCodeToCharacter(vk | (isShiftOrCaps ? CAPS_MASK : 0));
        if (restoreChar != 0) {
            appendUnicodeChar(inputs, static_cast<wchar_t>(restoreChar));
            if (IS_DOUBLE_CODE(vCodeTable)) g_syncKey.push_back(1);
        } else {
            appendVirtualKey(inputs, static_cast<WORD>(vk), isKeyDown(VK_SHIFT));
        }
    }

    if (g_pData->code == vRestoreAndStartNewSession) {
        startNewSession();
    }

    flushInputs(inputs);
}

// --- Win32 Hook Procedures ---

LRESULT CALLBACK KeyboardProc(int nCode, WPARAM wParam, LPARAM lParam) {
    if (nCode != HC_ACTION || !g_pData) {
        return CallNextHookEx(g_keyboardHook, nCode, wParam, lParam);
    }

    const auto* kb = reinterpret_cast<const KBDLLHOOKSTRUCT*>(lParam);

    // Ignore events synthesized by XKey itself
    if ((kb->flags & LLKHF_INJECTED) && kb->dwExtraInfo == kXKeyExtraInfo) {
        return CallNextHookEx(g_keyboardHook, nCode, wParam, lParam);
    }

    if (g_suspended) {
        return CallNextHookEx(g_keyboardHook, nCode, wParam, lParam);
    }

    const bool isDown = (wParam == WM_KEYDOWN || wParam == WM_SYSKEYDOWN);
    const bool isUp = (wParam == WM_KEYUP || wParam == WM_SYSKEYUP);
    if (!isDown && !isUp) {
        return CallNextHookEx(g_keyboardHook, nCode, wParam, lParam);
    }

    const DWORD vk = kb->vkCode;

    // Track modifier-only hotkeys (e.g. Ctrl+Shift) and temp-off modifiers
    if (isModifierVK(vk)) {
        uint32_t modNow = currentModifierMask();
        if (isDown) {
            if (vk == VK_CONTROL || vk == VK_LCONTROL || vk == VK_RCONTROL) modNow |= 0x100;
            if (vk == VK_MENU || vk == VK_LMENU || vk == VK_RMENU) modNow |= 0x200;
            if (vk == VK_LWIN || vk == VK_RWIN) modNow |= 0x400;
            if (vk == VK_SHIFT || vk == VK_LSHIFT || vk == VK_RSHIFT) modNow |= 0x800;
            if (modNow > g_lastModMask) {
                g_lastModMask = modNow;
                g_hasUsedKeyWithMod = false;
            }
        } else if (isUp) {
            if (g_lastModMask != 0 && !g_hasUsedKeyWithMod) {
                if (GET_SWITCH_KEY(vSwitchKeyStatus) == 0xFE &&
                    checkHotKey(vSwitchKeyStatus, g_lastModMask, 0xFE, false)) {
                    g_lastModMask = 0;
                    switchLanguageFromHook();
                    return CallNextHookEx(g_keyboardHook, nCode, wParam, lParam);
                }
                if (GET_SWITCH_KEY(convertToolHotKey) == 0xFE &&
                    checkHotKey(convertToolHotKey, g_lastModMask, 0xFE, false)) {
                    g_lastModMask = 0;
                    if (g_onQuickConvert) g_onQuickConvert();
                    return CallNextHookEx(g_keyboardHook, nCode, wParam, lParam);
                }
                if (vTempOffSpelling && g_lastModMask == 0x100) {
                    vTempOffSpellChecking();
                }
                if (vTempOffOpenKey && g_lastModMask == 0x200) {
                    vTempOffEngine(true);
                }
            }
            // Clear once all modifiers are released
            uint32_t remaining = currentModifierMask();
            if (vk == VK_CONTROL || vk == VK_LCONTROL || vk == VK_RCONTROL) remaining &= ~0x100u;
            if (vk == VK_MENU || vk == VK_LMENU || vk == VK_RMENU) remaining &= ~0x200u;
            if (vk == VK_LWIN || vk == VK_RWIN) remaining &= ~0x400u;
            if (vk == VK_SHIFT || vk == VK_LSHIFT || vk == VK_RSHIFT) remaining &= ~0x800u;
            if (remaining == 0) {
                g_lastModMask = 0;
                g_hasUsedKeyWithMod = false;
            }
        }
        return CallNextHookEx(g_keyboardHook, nCode, wParam, lParam);
    }

    if (!isDown) {
        return CallNextHookEx(g_keyboardHook, nCode, wParam, lParam);
    }

    // Non-modifier key pressed -> cancel modifier-only sequence
    g_hasUsedKeyWithMod = true;
    uint32_t modMask = currentModifierMask();

    // Check key-based switch language hotkey
    if (GET_SWITCH_KEY(vSwitchKeyStatus) != 0xFE &&
        checkHotKey(vSwitchKeyStatus, modMask, vk, true)) {
        g_lastModMask = 0;
        switchLanguageFromHook();
        return 1; // consume
    }

    // Check key-based quick convert hotkey
    if (GET_SWITCH_KEY(convertToolHotKey) != 0xFE &&
        checkHotKey(convertToolHotKey, modMask, vk, true)) {
        g_lastModMask = 0;
        if (g_onQuickConvert) g_onQuickConvert();
        return 1; // consume
    }

    // Ensure foreground window tracking is up to date
    handleActiveWindowChanged(GetForegroundWindow());

    const bool hasShift = (modMask & 0x800) != 0;
    const bool hasCaps = isCapsLockOn();
    const bool otherControlKey = (modMask & (0x100 | 0x200 | 0x400)) != 0 ||
                                 (vk >= VK_NUMPAD0 && vk <= VK_DIVIDE);
    const bool isEffectiveCaps = hasShift ^ hasCaps;
    const Uint8 capsStatus = hasShift ? (hasCaps ? 0 : 1) : (hasCaps ? 2 : 0);

    // English mode (optional macro expansion)
    if (vLanguage == 0) {
        if (vUseMacro && vUseMacroInEnglishMode) {
            vEnglishMode(vKeyEventState::KeyDown, static_cast<Uint16>(vk), isEffectiveCaps, otherControlKey);
            if (g_pData->code == vReplaceMaro) {
                sendMacroResult(vk, isEffectiveCaps);
                return 1;
            }
        }
        return CallNextHookEx(g_keyboardHook, nCode, wParam, lParam);
    }

    // Turn off Vietnamese when another OS keyboard layout is selected
    if (vOtherLanguage && !isCurrentKeyboardLayoutEnglish()) {
        return CallNextHookEx(g_keyboardHook, nCode, wParam, lParam);
    }

    vKeyHandleEvent(vKeyEvent::Keyboard, vKeyEventState::KeyDown, static_cast<Uint16>(vk), capsStatus, otherControlKey);

    if (g_pData->code == vDoNothing) {
        if (IS_DOUBLE_CODE(vCodeTable)) {
            if (g_pData->extCode == 1) {
                g_syncKey.clear();
            } else if (g_pData->extCode == 2) {
                if (g_syncKey.size() > 0) {
                    if (g_syncKey.back() > 1) {
                        vector<INPUT> extraBs;
                        appendVirtualKey(extraBs, VK_BACK);
                        flushInputs(extraBs);
                    }
                    g_syncKey.pop_back();
                }
            } else if (g_pData->extCode == 3) {
                g_syncKey.push_back(1);
            }
        }
        return CallNextHookEx(g_keyboardHook, nCode, wParam, lParam);
    }

    if (g_pData->code == vWillProcess || g_pData->code == vRestore || g_pData->code == vRestoreAndStartNewSession) {
        sendEngineResult(vk, isEffectiveCaps);
        return 1; // swallow original keystroke
    }

    if (g_pData->code == vReplaceMaro) {
        sendMacroResult(vk, isEffectiveCaps);
        return 1;
    }

    return CallNextHookEx(g_keyboardHook, nCode, wParam, lParam);
}

LRESULT CALLBACK MouseProc(int nCode, WPARAM wParam, LPARAM lParam) {
    if (nCode == HC_ACTION && g_pData && !g_suspended) {
        if (wParam == WM_LBUTTONDOWN || wParam == WM_RBUTTONDOWN || wParam == WM_MBUTTONDOWN) {
            vKeyHandleEvent(vKeyEvent::Mouse, vKeyEventState::MouseDown, 0);
            g_syncKey.clear();
        }
    }
    return CallNextHookEx(g_mouseHook, nCode, wParam, lParam);
}

void CALLBACK WinEventProc(
    HWINEVENTHOOK /*hook*/,
    DWORD event,
    HWND hwnd,
    LONG /*idObject*/,
    LONG /*idChild*/,
    DWORD /*dwEventThread*/,
    DWORD /*dwmsEventTime*/) {
    if (event == EVENT_SYSTEM_FOREGROUND && hwnd) {
        handleActiveWindowChanged(hwnd);
    }
}

} // namespace

BOOL APIENTRY DllMain(HMODULE hModule, DWORD ul_reason_for_call, LPVOID /*lpReserved*/) {
    if (ul_reason_for_call == DLL_PROCESS_ATTACH) {
        g_hModule = hModule;
        DisableThreadLibraryCalls(hModule);
    } else if (ul_reason_for_call == DLL_PROCESS_DETACH) {
        XKeyStopHook();
    }
    return TRUE;
}

extern "C" {

XKEY_API void __stdcall XKeyInit(void) {
    if (!g_initialized) {
        g_pData = static_cast<vKeyHookState*>(vKeyInit());
        convertToolHotKey = static_cast<int>(XKEY_WIN_EMPTY_HOTKEY);
        g_initialized = true;
    }
}

XKEY_API int32_t __stdcall XKeyStartHook(void) {
    XKeyInit();
    if (g_keyboardHook != nullptr) {
        return 1;
    }

    g_keyboardHook = SetWindowsHookExW(WH_KEYBOARD_LL, KeyboardProc, g_hModule, 0);
    if (!g_keyboardHook) {
        return 0;
    }

    g_mouseHook = SetWindowsHookExW(WH_MOUSE_LL, MouseProc, g_hModule, 0);
    g_foregroundHook = SetWinEventHook(
        EVENT_SYSTEM_FOREGROUND,
        EVENT_SYSTEM_FOREGROUND,
        nullptr,
        WinEventProc,
        0,
        0,
        WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);

    handleActiveWindowChanged(GetForegroundWindow());
    return 1;
}

XKEY_API void __stdcall XKeyStopHook(void) {
    if (g_foregroundHook) {
        UnhookWinEvent(g_foregroundHook);
        g_foregroundHook = nullptr;
    }
    if (g_mouseHook) {
        UnhookWindowsHookEx(g_mouseHook);
        g_mouseHook = nullptr;
    }
    if (g_keyboardHook) {
        UnhookWindowsHookEx(g_keyboardHook);
        g_keyboardHook = nullptr;
    }
}

XKEY_API int32_t __stdcall XKeyIsHookRunning(void) {
    return g_keyboardHook != nullptr ? 1 : 0;
}

XKEY_API int32_t __stdcall XKeyEnsureHookHealthy(void) {
    if (g_keyboardHook == nullptr) {
        return XKeyStartHook();
    }
    return 1;
}

XKEY_API void __stdcall XKeySetSuspended(int32_t suspended) {
    g_suspended = (suspended != 0);
    if (!g_suspended) {
        startNewSession();
        g_syncKey.clear();
    }
}

XKEY_API void __stdcall XKeyRequestNewSession(void) {
    if (!g_initialized) return;
    vKeyHandleEvent(vKeyEvent::Mouse, vKeyEventState::MouseDown, 0);
    g_syncKey.clear();
}

XKEY_API void __stdcall XKeySetCallbacks(
    XKeyStateChangedCallback onStateChanged,
    XKeyQuickConvertCallback onQuickConvert,
    XKeySmartSwitchDirtyCallback onSmartSwitchDirty) {
    g_onStateChanged = onStateChanged;
    g_onQuickConvert = onQuickConvert;
    g_onSmartSwitchDirty = onSmartSwitchDirty;
}

XKEY_API void __stdcall XKeyApplyConfig(const XKeyEngineConfig* config) {
    if (!config) return;
    XKeyInit();
    bool codeTableChanged = (vCodeTable != config->codeTable);
    bool spellingChanged = (vCheckSpelling != config->checkSpelling);

    vLanguage = config->language;
    vInputType = config->inputType;
    vCodeTable = max(0, min(4, static_cast<int>(config->codeTable)));
    vSwitchKeyStatus = config->switchKeyStatus != 0 ? config->switchKeyStatus : static_cast<int>(XKEY_WIN_DEFAULT_SWITCH_STATUS);
    vCheckSpelling = config->checkSpelling;
    vUseModernOrthography = config->useModernOrthography;
    vFreeMark = config->freeMark;
    vQuickTelex = config->quickTelex;
    vRestoreIfWrongSpelling = config->restoreIfWrongSpelling;
    vFixRecommendBrowser = config->fixRecommendBrowser;
    vUpperCaseFirstChar = config->upperCaseFirstChar;
    vTempOffSpelling = config->tempOffSpelling;
    vAllowConsonantZFWJ = config->allowConsonantZFWJ;
    vQuickStartConsonant = config->quickStartConsonant;
    vQuickEndConsonant = config->quickEndConsonant;
    vTempOffOpenKey = config->tempOffEngineByAlt;
    vOtherLanguage = config->otherLanguage;
    vUseMacro = config->useMacro;
    vUseMacroInEnglishMode = config->useMacroInEnglishMode;
    vAutoCapsMacro = config->autoCapsMacro;
    vUseSmartSwitchKey = config->useSmartSwitchKey;
    vRememberCode = config->rememberCode;
    vSendKeyStepByStep = config->sendKeyStepByStep;

    if (spellingChanged) vSetCheckSpelling();
    if (codeTableChanged) onTableCodeChange();
}

XKEY_API void __stdcall XKeyGetConfig(XKeyEngineConfig* outConfig) {
    if (!outConfig) return;
    outConfig->language = vLanguage;
    outConfig->inputType = vInputType;
    outConfig->codeTable = vCodeTable;
    outConfig->switchKeyStatus = vSwitchKeyStatus;
    outConfig->checkSpelling = vCheckSpelling;
    outConfig->useModernOrthography = vUseModernOrthography;
    outConfig->freeMark = vFreeMark;
    outConfig->quickTelex = vQuickTelex;
    outConfig->restoreIfWrongSpelling = vRestoreIfWrongSpelling;
    outConfig->fixRecommendBrowser = vFixRecommendBrowser;
    outConfig->upperCaseFirstChar = vUpperCaseFirstChar;
    outConfig->tempOffSpelling = vTempOffSpelling;
    outConfig->allowConsonantZFWJ = vAllowConsonantZFWJ;
    outConfig->quickStartConsonant = vQuickStartConsonant;
    outConfig->quickEndConsonant = vQuickEndConsonant;
    outConfig->tempOffEngineByAlt = vTempOffOpenKey;
    outConfig->otherLanguage = vOtherLanguage;
    outConfig->useMacro = vUseMacro;
    outConfig->useMacroInEnglishMode = vUseMacroInEnglishMode;
    outConfig->autoCapsMacro = vAutoCapsMacro;
    outConfig->useSmartSwitchKey = vUseSmartSwitchKey;
    outConfig->rememberCode = vRememberCode;
    outConfig->sendKeyStepByStep = vSendKeyStepByStep;
}

XKEY_API void __stdcall XKeySetLanguage(int32_t language) {
    vLanguage = language ? 1 : 0;
    startNewSession();
    g_syncKey.clear();
    if (vUseSmartSwitchKey && !g_frontMostExe.empty() && g_frontMostExe != "UnknownApp") {
        setAppInputMethodStatus(g_frontMostExe, vLanguage | (vCodeTable << 1));
        notifySmartSwitchDirty();
    }
    notifyStateChanged();
}

XKEY_API void __stdcall XKeyToggleLanguage(void) {
    XKeySetLanguage(vLanguage == 0 ? 1 : 0);
}

XKEY_API void __stdcall XKeySetInputType(int32_t inputType) {
    vInputType = max(0, min(3, static_cast<int>(inputType)));
    startNewSession();
    notifyStateChanged();
}

XKEY_API void __stdcall XKeySetCodeTable(int32_t codeTable) {
    vCodeTable = max(0, min(4, static_cast<int>(codeTable)));
    onTableCodeChange();
    if (vRememberCode && !g_frontMostExe.empty() && g_frontMostExe != "UnknownApp") {
        setAppInputMethodStatus(g_frontMostExe, vLanguage | (vCodeTable << 1));
        notifySmartSwitchDirty();
    }
    notifyStateChanged();
}

XKEY_API void __stdcall XKeyLoadMacroData(const uint8_t* data, int32_t size) {
    XKeyInit();
    initMacroMap(data, size);
    refreshMacroCache();
}

XKEY_API int32_t __stdcall XKeySaveMacroData(uint8_t* outBuf, int32_t capacity) {
    vector<Byte> data;
    getMacroSaveData(data);
    int32_t needed = static_cast<int32_t>(data.size());
    if (outBuf && capacity >= needed && needed > 0) {
        memcpy(outBuf, data.data(), data.size());
    }
    return needed;
}

XKEY_API int32_t __stdcall XKeyGetMacroCount(void) {
    refreshMacroCache();
    return static_cast<int32_t>(g_macroTextCache.size());
}

XKEY_API int32_t __stdcall XKeyGetMacroAt(
    int32_t index,
    char* textOut, int32_t textCap,
    char* contentOut, int32_t contentCap) {
    if (index < 0 || static_cast<size_t>(index) >= g_macroTextCache.size()) {
        return 0;
    }
    const string& t = g_macroTextCache[index];
    const string& c = g_macroContentCache[index];
    if (textOut && textCap > 0) {
        size_t n = min(t.size(), static_cast<size_t>(textCap - 1));
        memcpy(textOut, t.data(), n);
        textOut[n] = '\0';
    }
    if (contentOut && contentCap > 0) {
        size_t n = min(c.size(), static_cast<size_t>(contentCap - 1));
        memcpy(contentOut, c.data(), n);
        contentOut[n] = '\0';
    }
    return 1;
}

XKEY_API int32_t __stdcall XKeyAddMacro(const char* textUtf8, const char* contentUtf8) {
    if (!textUtf8 || !contentUtf8) return 0;
    bool ok = addMacro(string(textUtf8), string(contentUtf8));
    refreshMacroCache();
    return ok ? 1 : 0;
}

XKEY_API int32_t __stdcall XKeyDeleteMacro(const char* textUtf8) {
    if (!textUtf8) return 0;
    bool ok = deleteMacro(string(textUtf8));
    refreshMacroCache();
    return ok ? 1 : 0;
}

XKEY_API void __stdcall XKeyImportMacrosFromFile(const char* pathUtf8, int32_t append) {
    if (!pathUtf8) return;
    readFromFile(string(pathUtf8), append != 0);
    refreshMacroCache();
}

XKEY_API void __stdcall XKeyExportMacrosToFile(const char* pathUtf8) {
    if (!pathUtf8) return;
    saveToFile(string(pathUtf8));
}

XKEY_API void __stdcall XKeyLoadSmartSwitchData(const uint8_t* data, int32_t size) {
    XKeyInit();
    initSmartSwitchKey(data, size);
}

XKEY_API int32_t __stdcall XKeySaveSmartSwitchData(uint8_t* outBuf, int32_t capacity) {
    vector<Byte> data;
    getSmartSwitchKeySaveData(data);
    int32_t needed = static_cast<int32_t>(data.size());
    if (outBuf && capacity >= needed && needed > 0) {
        memcpy(outBuf, data.data(), data.size());
    }
    return needed;
}

XKEY_API void __stdcall XKeySetConvertConfig(const XKeyConvertConfig* config) {
    if (!config) return;
    convertToolFromCode = static_cast<Uint8>(config->fromCode);
    convertToolToCode = static_cast<Uint8>(config->toCode);
    convertToolToAllCaps = config->toAllCaps != 0;
    convertToolToAllNonCaps = config->toAllNonCaps != 0;
    convertToolToCapsFirstLetter = config->toCapsFirstLetter != 0;
    convertToolToCapsEachWord = config->toCapsEachWord != 0;
    convertToolRemoveMark = config->removeMark != 0;
    convertToolHotKey = config->hotKey != 0 ? config->hotKey : static_cast<int>(XKEY_WIN_EMPTY_HOTKEY);
}

XKEY_API int32_t __stdcall XKeyConvertText(const char* inputUtf8, char* outputUtf8, int32_t outCapacity) {
    if (!inputUtf8) return 0;
    string converted = convertUtil(string(inputUtf8));
    int32_t needed = static_cast<int32_t>(converted.size()) + 1;
    if (outputUtf8 && outCapacity >= needed) {
        memcpy(outputUtf8, converted.data(), converted.size());
        outputUtf8[converted.size()] = '\0';
    }
    return needed;
}

} // extern "C"
