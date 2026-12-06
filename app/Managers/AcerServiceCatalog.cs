using System;
using System.Collections.Generic;

namespace Nitrous.Managers;

public enum AcerServiceCategory
{
    CoreSense = 0,
    CareAndQuickAccess = 1,
    AiCamera = 2,
    OemBloat = 3,
}

public sealed record AcerServiceMetadata(
    string ServiceName,
    string ShortTitle,
    AcerServiceCategory Category,
    bool RecommendedOff,
    string WhatItDoes,
    string WhatItAffects,
    string IfTurnedOff,
    string NitrousCoverage);

/// <summary>
/// Curated metadata catalog of Acer OEM background services, their hardware/software impact,
/// and whether Nitrous already covers their functionality.
/// </summary>
public static class AcerServiceCatalog
{
    public static readonly string[] QuickAccessOsdServices = ["AcerQAAgentSvis", "QASvc"];

    public static bool IsQuickAccessOsdService(string? serviceName) =>
        !string.IsNullOrWhiteSpace(serviceName) &&
        Array.Exists(QuickAccessOsdServices, s => string.Equals(s, serviceName, StringComparison.OrdinalIgnoreCase));

    public static IReadOnlyList<AcerServiceMetadata> All { get; } =
    [
        // Core Sense & Hardware (RecommendedOff = true)
        new(
            "AASSvc",
            "Acer Agent Service",
            AcerServiceCategory.CoreSense,
            true,
            "Core NitroSense V4/V5 and PredatorSense backend daemon (AcerCentralService.exe).",
            "OEM fan/power profiles, Nitro/Predator hotkey launches, and OEM DTS hooks.",
            "NitroSense/PredatorSense stops controlling hardware. Eliminates OEM profile/fan overrides fighting Nitrous.",
            "Fully replaced by Nitrous WMI EC control and NitroKeyHook."),
        new(
            "ASMSvc",
            "Acer System Monitor Service",
            AcerServiceCategory.CoreSense,
            true,
            "System telemetry daemon (AcerSystemCentralService.exe) polling CPU/GPU sensors and launching UWP Sense apps.",
            "OEM monitoring charts and UWP Sense startup. Known for handle/RAM leaks and dGPU wakeups.",
            "OEM telemetry stops. Frees RAM and helps keep the dGPU in D3Cold on battery.",
            "Fully replaced by Nitrous D3Cold-safe telemetry."),
        new(
            "AcerLightingService",
            "Acer Lighting Service",
            AcerServiceCategory.CoreSense,
            true,
            "OEM RGB controller (AcerLightingService.exe, OpenRGB.exe) for keyboards, lightbars, and lid logos.",
            "NitroSense/PredatorSense lighting tab and chassis/lid RGB zones.",
            "OEM lighting app stops. Chassis lightbars/lid logos lose OEM control; avoids write conflicts with Nitrous keyboard control.",
            "Keyboard 4-zone RGB and ENE HID effects are handled directly by Nitrous."),
        new(
            "NitroSenseService",
            "NitroSense Service (Legacy)",
            AcerServiceCategory.CoreSense,
            true,
            "Legacy V3 NitroSense backend service for fans, power modes, Nitro key, and keyboard RGB.",
            "Legacy NitroSense app (AN515/AN517 era).",
            "Legacy NitroSense stops functioning; prevents OEM EC overrides.",
            "Fully replaced by Nitrous."),
        new(
            "PredatorSenseService",
            "PredatorSense Service (Legacy)",
            AcerServiceCategory.CoreSense,
            true,
            "Legacy V3 PredatorSense backend service for fans, power modes, OC, macros, and RGB.",
            "Legacy PredatorSense app and Predator macro keys.",
            "Legacy PredatorSense and macro keys stop; prevents OEM EC/GPU overrides.",
            "Power, fans, GPU offsets, and keyboard RGB are replaced by Nitrous."),

        // Care Center & Quick Access (RecommendedOff = true)
        new(
            "ACCSvc",
            "Acer Care Center Core Service",
            AcerServiceCategory.CareAndQuickAccess,
            true,
            "Win32 Acer Care Center core service (ACCSvc.exe) for battery charge limit, diagnostics, and OEM updates.",
            "Acer Care Center desktop utility.",
            "Care Center fails to initialize; no impact on Windows stability or updates.",
            "80% charge limit and battery health readout are built into Nitrous."),
        new(
            "ACCStd",
            "Acer Care Center Daemon",
            AcerServiceCategory.CareAndQuickAccess,
            true,
            "Legacy Acer Care Center background daemon for system checkups and scheduled maintenance.",
            "Legacy Acer Care Center background tasks.",
            "Stops background Care Center polling and CPU spikes; no Windows impact.",
            "Battery health and charge limit are built into Nitrous."),
        new(
            "ACCUserAgent",
            "Acer Care Center User Agent",
            AcerServiceCategory.CareAndQuickAccess,
            true,
            "User-session helper process for Acer Care Center tray notifications and UI hooks.",
            "Acer Care Center user tray/popups.",
            "Care Center notifications stop; no Windows impact.",
            "Not needed with Nitrous."),
        new(
            "AcerCCAgentSvis",
            "Acer Care Center UWP Agent",
            AcerServiceCategory.CareAndQuickAccess,
            true,
            "UWP/Store bridge agent (AcerCCAgent.exe) connecting the Store Care Center app to system APIs.",
            "Microsoft Store Acer Care Center app.",
            "Store Care Center cannot read or apply settings; no Windows impact.",
            "80% charge limit and battery health are built into Nitrous."),
        new(
            "AcerQAAgentSvis",
            "Acer Quick Access UWP Agent",
            AcerServiceCategory.CareAndQuickAccess,
            true,
            "UWP/Store Quick Access agent (AcerQAAgent.exe) for Bluelight Shield, USB power-off charging, and Fn OSD.",
            "Acer Quick Access app and OEM Caps/Num Lock OSD.",
            "Quick Access toggles and OEM OSD stop. Windows Night Light replaces Bluelight Shield.",
            "USB power-off charging and Caps/Num Lock OSD are built into Nitrous."),
        new(
            "QASvc",
            "Acer Quick Access (Legacy)",
            AcerServiceCategory.CareAndQuickAccess,
            true,
            "Legacy Win32 Acer Quick Access service (QASvc.exe) for hardware quick toggles and Bluelight Shield.",
            "Legacy Acer Quick Access utility and OEM OSD.",
            "Legacy Quick Access toggles stop; Windows Night Light replaces Bluelight Shield.",
            "USB power-off charging and Caps/Num Lock OSD are built into Nitrous."),
        new(
            "AcerDIAgentSvis",
            "Acer Device Info Agent",
            AcerServiceCategory.CareAndQuickAccess,
            true,
            "Acer Device Info agent (AcerDIAgent.exe) reporting model, serial number, and hardware inventory to OEM apps.",
            "Auto-filled device info inside Acer support/utility apps.",
            "Acer OEM apps cannot auto-read serial/model metadata; no Windows impact.",
            "Nitrous reads system model directly from SMBIOS/WMI."),

        // AI Camera / PurifiedView (RecommendedOff = false)
        new(
            "AcerARTAIMMXDriverService",
            "Acer AI Camera DMFT Bridge",
            AcerServiceCategory.AiCamera,
            false,
            "Camera DMFT bridge (AAADSvc.exe) initializing Acer's AI multimedia camera pipeline.",
            "Acer PurifiedView and LiveArt webcam transform hooks.",
            "Disables Acer AI camera effects. Standard Windows webcam keeps working via UVC drivers.",
            "Not replaced (optional Acer webcam feature)."),
        new(
            "AcerARTAIMMXService",
            "Acer AI Multimedia Engine",
            AcerServiceCategory.AiCamera,
            false,
            "Runtime AI multimedia engine (ARTAimmxService.exe) for PurifiedView and LiveArt processing.",
            "Webcam background blur, auto-framing, gaze correction, and LiveArt.",
            "Loses Acer PurifiedView/LiveArt effects. Standard webcam and Windows Studio Effects unaffected.",
            "Not replaced (optional Acer webcam feature)."),
        new(
            "AcerPixyService",
            "Acer Pixy Tracking Service",
            AcerServiceCategory.AiCamera,
            false,
            "Camera AI tracking and overlay companion service (AcerPixyService.exe).",
            "Acer Pixy / PurifiedView subject tracking overlays.",
            "Loses Acer AI tracking overlays. Standard webcam keeps working normally.",
            "Not replaced (optional Acer webcam feature)."),
        new(
            "AcerGAICameraService",
            "Acer GAI Camera Extension",
            AcerServiceCategory.AiCamera,
            false,
            "Neural-network FP16 generative AI webcam extension (AcerGAICameraService.exe).",
            "Acer Generative AI camera enhancement filters.",
            "Loses Acer GAI webcam filters; saves background RAM. Standard webcam unaffected.",
            "Not replaced (optional Acer webcam feature)."),

        // OEM Provisioning, Experience Hub & Telemetry (RecommendedOff = true)
        new(
            "AcerEZSvc",
            "Acer Experience Zone Service",
            AcerServiceCategory.OemBloat,
            true,
            "Local HTTPS web server (AcerEZService.exe) backing the Acer Experience Zone feature showcase hub.",
            "Acer Experience Zone promotional/tutorial hub inside AcerSense/NitroSense.",
            "Experience Zone hub stops loading; zero hardware or Windows impact.",
            "Not needed."),
        new(
            "AcerServiceSvc",
            "Acer Service Wrapper (Node.js)",
            AcerServiceCategory.OemBloat,
            true,
            "Bundled Node.js service wrapper (AcerServiceWrapper.exe -> AcerService.exe) for OEM support and cloud config.",
            "Acer support links and cloud configuration sync.",
            "OEM cloud/support wrapper stops; zero hardware or Windows impact.",
            "Not needed."),
        new(
            "AcerDeviceEnablingServiceV2",
            "Acer Device Enabling V2",
            AcerServiceCategory.OemBloat,
            true,
            "Device registration, first-use boot enablement (FUB.exe), and OEM data updater (DataUpdate.exe).",
            "Acer OEM registration and promotional feature enablement pushes.",
            "OEM registration/data pushes stop; Windows and laptop hardware operate normally.",
            "Not needed."),
        new(
            "AcerConfigurationService",
            "Acer Configuration Service",
            AcerServiceCategory.OemBloat,
            true,
            "Legacy Acer OEM configuration and app provisioning service.",
            "Pre-installed Acer app config updates.",
            "OEM config pushes stop; zero hardware or Windows impact.",
            "Not needed."),
        new(
            "AcerAgent",
            "Acer Agent (Legacy)",
            AcerServiceCategory.OemBloat,
            true,
            "Legacy Acer Agent / Acer Portal background telemetry and update notifier.",
            "Legacy Acer Portal and OEM update prompts.",
            "Legacy Acer telemetry/update prompts stop; zero hardware or Windows impact.",
            "Not needed."),
    ];

    private static readonly Dictionary<string, AcerServiceMetadata> ByName = BuildLookup();

    private static Dictionary<string, AcerServiceMetadata> BuildLookup()
    {
        var map = new Dictionary<string, AcerServiceMetadata>(All.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var entry in All)
        {
            map[entry.ServiceName] = entry;
        }
        return map;
    }

    public static AcerServiceMetadata GetMetadata(string? serviceName)
    {
        if (!string.IsNullOrWhiteSpace(serviceName) && ByName.TryGetValue(serviceName, out var metadata))
        {
            return metadata;
        }

        string safeName = string.IsNullOrWhiteSpace(serviceName) ? "UnknownService" : serviceName;
        return new AcerServiceMetadata(
            safeName,
            safeName,
            AcerServiceCategory.OemBloat,
            false,
            "Acer OEM background service.",
            "Acer OEM software integrations.",
            "OEM integration features for this service will stop.",
            "Not cataloged.");
    }

    public static string GetCategoryLabel(AcerServiceCategory category) => category switch
    {
        AcerServiceCategory.CoreSense => "CORE SENSE & HARDWARE",
        AcerServiceCategory.CareAndQuickAccess => "CARE CENTER & QUICK ACCESS",
        AcerServiceCategory.AiCamera => "AI CAMERA & PURIFIEDVIEW",
        AcerServiceCategory.OemBloat => "OEM PROVISIONING & BLOAT",
        _ => "OTHER SERVICES",
    };

    public static int GetCategoryOrder(AcerServiceCategory category) => (int)category;
}
