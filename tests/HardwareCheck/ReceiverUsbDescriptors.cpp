// Reads the Ultimate 2C receiver's device and configuration descriptors via the Windows hub.
#include <windows.h>
#include <cfgmgr32.h>
#include <initguid.h>
#include <usbiodef.h>
#include <usbioctl.h>

#include <cstdio>
#include <cwchar>
#include <vector>

static void print_hex(const char* label, const void* data, size_t size)
{
    const auto* bytes = static_cast<const unsigned char*>(data);
    std::printf("%s", label);
    for (size_t i = 0; i < size; ++i)
        std::printf("%02X", static_cast<unsigned>(bytes[i]));
    std::putchar('\n');
}

static bool capture_configuration(HANDLE hub, ULONG port)
{
    // One request for the header, then the exact length that the device declares.
    std::vector<unsigned char> buffer(sizeof(USB_DESCRIPTOR_REQUEST) + sizeof(USB_CONFIGURATION_DESCRIPTOR));
    for (int pass = 0; pass < 2; ++pass)
    {
        auto* request = reinterpret_cast<USB_DESCRIPTOR_REQUEST*>(buffer.data());
        const auto capacity = static_cast<USHORT>(buffer.size() - sizeof(USB_DESCRIPTOR_REQUEST));
        request->ConnectionIndex = port;
        request->SetupPacket.bmRequest = 0x80;
        request->SetupPacket.bRequest = USB_REQUEST_GET_DESCRIPTOR;
        request->SetupPacket.wValue = USB_CONFIGURATION_DESCRIPTOR_TYPE << 8;
        request->SetupPacket.wIndex = 0;
        request->SetupPacket.wLength = capacity;
        const auto length = static_cast<DWORD>(buffer.size());
        DWORD actual{};
        if (!DeviceIoControl(hub, IOCTL_USB_GET_DESCRIPTOR_FROM_NODE_CONNECTION, request, length, request, length,
            &actual, nullptr) || actual < sizeof(USB_DESCRIPTOR_REQUEST) + sizeof(USB_CONFIGURATION_DESCRIPTOR))
            return false;

        const auto* header = reinterpret_cast<const USB_CONFIGURATION_DESCRIPTOR*>(request->Data);
        const auto total = header->wTotalLength;
        if (header->bDescriptorType != USB_CONFIGURATION_DESCRIPTOR_TYPE ||
            header->bLength != sizeof(USB_CONFIGURATION_DESCRIPTOR) || total < header->bLength)
            return false;
        if (pass == 0)
            buffer.resize(sizeof(USB_DESCRIPTOR_REQUEST) + total);
        else if (total == capacity && actual >= sizeof(USB_DESCRIPTOR_REQUEST) + total)
        {
            print_hex("Configuration descriptor ", request->Data, total);
            return true;
        }
    }
    return false;
}

static bool capture_hub(HANDLE hub)
{
    USB_NODE_INFORMATION info{};
    info.NodeType = UsbHub;
    DWORD actual{};
    if (!DeviceIoControl(hub, IOCTL_USB_GET_NODE_INFORMATION, &info, sizeof(info), &info, sizeof(info),
        &actual, nullptr))
        return false;

    bool captured = false;
    for (ULONG port = 1; port <= info.u.HubInformation.HubDescriptor.bNumberOfPorts; ++port)
    {
        alignas(USB_NODE_CONNECTION_INFORMATION_EX) unsigned char buffer[
            sizeof(USB_NODE_CONNECTION_INFORMATION_EX) + 32 * sizeof(USB_PIPE_INFO)]{};
        auto* connection = reinterpret_cast<USB_NODE_CONNECTION_INFORMATION_EX*>(buffer);
        connection->ConnectionIndex = port;
        if (!DeviceIoControl(hub, IOCTL_USB_GET_NODE_CONNECTION_INFORMATION_EX, buffer, sizeof(buffer),
            buffer, sizeof(buffer), &actual, nullptr))
            continue;

        const auto& device = connection->DeviceDescriptor;
        if (connection->ConnectionStatus != DeviceConnected || device.idVendor != 0x2DC8 ||
            (device.idProduct != 0x301C && device.idProduct != 0x310A))
            continue;

        std::printf("Device %04X:%04X at hub port %lu\n",
            static_cast<unsigned>(device.idVendor), static_cast<unsigned>(device.idProduct), port);
        print_hex("Device descriptor ", &device, sizeof(device));
        if (capture_configuration(hub, port))
            captured = true;
        else
            std::fputs("Receiver configuration descriptor unavailable\n", stderr);
    }
    return captured;
}

int main()
{
    auto hub_guid = GUID_DEVINTERFACE_USB_HUB;
    ULONG count{};
    constexpr auto flags = CM_GET_DEVICE_INTERFACE_LIST_PRESENT;
    if (CM_Get_Device_Interface_List_SizeW(&count, &hub_guid, nullptr, flags) != CR_SUCCESS)
        return 1;
    std::vector<wchar_t> hubs(count);
    if (CM_Get_Device_Interface_ListW(&hub_guid, nullptr, hubs.data(), count, flags) != CR_SUCCESS)
        return 1;

    bool captured = false;
    for (const auto* path = hubs.data(); *path; path += std::wcslen(path) + 1)
    {
        const auto hub = CreateFileW(path, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, nullptr,
            OPEN_EXISTING, 0, nullptr);
        if (hub == INVALID_HANDLE_VALUE)
            continue;
        captured |= capture_hub(hub);
        CloseHandle(hub);
    }
    return captured ? 0 : 1;
}
