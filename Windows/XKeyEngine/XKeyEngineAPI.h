//
//  XKeyEngineAPI.h
//  XKeyEngine (Windows native C++ DLL)
//
//  C ABI exported to the C# WPF host via P/Invoke.
//

#pragma once

#include <stdint.h>

#ifdef XKEY_ENGINE_EXPORTS
#define XKEY_API __declspec(dllexport)
#else
#define XKEY_API __declspec(dllimport)
#endif

// Default Windows switch hotkey: Alt+Z (VK_Z = 0x5A, Alt bit = 0x200, display char 'z' = 0x7A)
#define XKEY_WIN_DEFAULT_SWITCH_STATUS 0x7A00025A
#define XKEY_WIN_EMPTY_HOTKEY          0xFE0000FE

#ifdef __cplusplus
extern "C" {
#endif

typedef struct XKeyEngineConfig {
    int32_t language;               // 0: English, 1: Vietnamese
    int32_t inputType;              // 0: Telex, 1: VNI, 2: Simple Telex 1, 3: Simple Telex 2
    int32_t codeTable;              // 0: Unicode, 1: TCVN3, 2: VNI-Win, 3: Unicode Compound, 4: CP1258
    int32_t switchKeyStatus;        // bitfield: [31:24]=char, 15=beep, 11=shift, 10=win, 9=alt, 8=ctrl, [7:0]=vk
    int32_t checkSpelling;
    int32_t useModernOrthography;
    int32_t freeMark;
    int32_t quickTelex;
    int32_t restoreIfWrongSpelling;
    int32_t fixRecommendBrowser;
    int32_t upperCaseFirstChar;
    int32_t tempOffSpelling;
    int32_t allowConsonantZFWJ;
    int32_t quickStartConsonant;
    int32_t quickEndConsonant;
    int32_t tempOffEngineByAlt;
    int32_t otherLanguage;
    int32_t useMacro;
    int32_t useMacroInEnglishMode;
    int32_t autoCapsMacro;
    int32_t useSmartSwitchKey;
    int32_t rememberCode;
    int32_t sendKeyStepByStep;
} XKeyEngineConfig;

typedef struct XKeyConvertConfig {
    int32_t fromCode;
    int32_t toCode;
    int32_t toAllCaps;
    int32_t toAllNonCaps;
    int32_t toCapsFirstLetter;
    int32_t toCapsEachWord;
    int32_t removeMark;
    int32_t hotKey;
} XKeyConvertConfig;

typedef void (__stdcall *XKeyStateChangedCallback)(int32_t language, int32_t codeTable);
typedef void (__stdcall *XKeyQuickConvertCallback)(void);
typedef void (__stdcall *XKeySmartSwitchDirtyCallback)(void);

// Lifecycle
XKEY_API void __stdcall XKeyInit(void);
XKEY_API int32_t __stdcall XKeyStartHook(void);
XKEY_API void __stdcall XKeyStopHook(void);
XKEY_API int32_t __stdcall XKeyIsHookRunning(void);
XKEY_API int32_t __stdcall XKeyEnsureHookHealthy(void);
XKEY_API void __stdcall XKeySetSuspended(int32_t suspended);
XKEY_API void __stdcall XKeyRequestNewSession(void);

// Callbacks (invoked on the hook/UI thread)
XKEY_API void __stdcall XKeySetCallbacks(
    XKeyStateChangedCallback onStateChanged,
    XKeyQuickConvertCallback onQuickConvert,
    XKeySmartSwitchDirtyCallback onSmartSwitchDirty);

// Configuration
XKEY_API void __stdcall XKeyApplyConfig(const XKeyEngineConfig* config);
XKEY_API void __stdcall XKeyGetConfig(XKeyEngineConfig* outConfig);
XKEY_API void __stdcall XKeySetLanguage(int32_t language);
XKEY_API void __stdcall XKeyToggleLanguage(void);
XKEY_API void __stdcall XKeySetInputType(int32_t inputType);
XKEY_API void __stdcall XKeySetCodeTable(int32_t codeTable);

// Macros (UTF-8 strings)
XKEY_API void __stdcall XKeyLoadMacroData(const uint8_t* data, int32_t size);
XKEY_API int32_t __stdcall XKeySaveMacroData(uint8_t* outBuf, int32_t capacity);
XKEY_API int32_t __stdcall XKeyGetMacroCount(void);
XKEY_API int32_t __stdcall XKeyGetMacroAt(
    int32_t index,
    char* textOut, int32_t textCap,
    char* contentOut, int32_t contentCap);
XKEY_API int32_t __stdcall XKeyAddMacro(const char* textUtf8, const char* contentUtf8);
XKEY_API int32_t __stdcall XKeyDeleteMacro(const char* textUtf8);
XKEY_API void __stdcall XKeyImportMacrosFromFile(const char* pathUtf8, int32_t append);
XKEY_API void __stdcall XKeyExportMacrosToFile(const char* pathUtf8);

// Smart Switch persistence
XKEY_API void __stdcall XKeyLoadSmartSwitchData(const uint8_t* data, int32_t size);
XKEY_API int32_t __stdcall XKeySaveSmartSwitchData(uint8_t* outBuf, int32_t capacity);

// Convert Tool
XKEY_API void __stdcall XKeySetConvertConfig(const XKeyConvertConfig* config);
XKEY_API int32_t __stdcall XKeyConvertText(const char* inputUtf8, char* outputUtf8, int32_t outCapacity);

#ifdef __cplusplus
}
#endif
