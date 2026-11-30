// Optional diagnostic for the inbox v0 ABI shipped in Windows SDK 10.0.26100.0.
#include <windows.h>
#include <GameInput.h>

#include <cstdio>
#include <limits>

static LONG gamepads;

static void CALLBACK report_device(GameInputCallbackToken, void*, IGameInputDevice* device,
    uint64_t, GameInputDeviceStatus current, GameInputDeviceStatus)
{
    if (!(current & GameInputDeviceConnected))
        return;
    InterlockedIncrement(&gamepads);

    const auto* info = device->GetDeviceInfo();
    const auto unevaluated = std::numeric_limits<float>::quiet_NaN();
    GameInputBatteryState battery{
        unevaluated, unevaluated, unevaluated, unevaluated, GameInputBatteryUnknown
    };
    device->GetBatteryState(&battery);
    std::printf("GameInput v0 %04X:%04X raw status=%d remaining=%g full=%g chargeRate=%g\n",
        static_cast<unsigned>(info->vendorId), static_cast<unsigned>(info->productId),
        static_cast<int>(battery.status), battery.remainingCapacity, battery.fullChargeCapacity, battery.chargeRate);
}

int main()
{
    const auto module = LoadLibraryExW(L"gameinput.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!module)
    {
        std::printf("GameInput v0 unavailable (Win32 error %lu)\n", GetLastError());
        return 1;
    }

    // GetProcAddress returns the generic FARPROC type. The installed SDK supplies the exact ABI.
#pragma warning(suppress: 4191)
    const auto create = reinterpret_cast<decltype(&GameInputCreate)>(GetProcAddress(module, "GameInputCreate"));
    if (!create)
    {
        std::puts("GameInput v0 unavailable (GameInputCreate export absent)");
        return 1;
    }

    IGameInput* input = nullptr;
    auto result = create(&input);
    if (FAILED(result))
    {
        std::printf("GameInputCreate failed (0x%08lX)\n", static_cast<unsigned long>(result));
        return 1;
    }

    GameInputCallbackToken token{};
    result = input->RegisterDeviceCallback(nullptr, GameInputKindGamepad, GameInputDeviceConnected,
        GameInputBlockingEnumeration, nullptr, report_device, &token);
    if (FAILED(result))
    {
        std::printf("GameInput device enumeration failed (0x%08lX)\n", static_cast<unsigned long>(result));
        input->Release();
        return 1;
    }

    if (!input->UnregisterCallback(token, 5000000))
    {
        std::puts("GameInput v0 callback did not finish");
        return 1;
    }
    if (gamepads == 0)
        std::puts("GameInput v0 enumerated no gamepads");
    input->Release();
    return 0;
}
