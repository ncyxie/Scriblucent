using System.Runtime.InteropServices;
using Scriblucent.AI.Protocol;

namespace Scriblucent.Services.AI;

/// <param name="Name">As in <see cref="CardNames"/>.</param>
/// <param name="Memory">Its own, in bytes; one built into the processor has little and takes the computer's.</param>
internal sealed record GraphicsCard(string Name, long Memory);

/// <summary>What AI has to work with on this computer, and what the person lets it use.</summary>
internal static class AiComputer
{
    /// <summary>The choice to leave every graphics card alone. The other choices are a card's name, or "" to let AI take the best.</summary>
    public const string Processor = "Processor";

    /// <summary>Installed, in bytes; probes put another in its place, as they do with <see cref="Cards"/>.</summary>
    public static long Memory { get; internal set; } = GetPhysicallyInstalledSystemMemory(out var kilobytes) ? (long)kilobytes * 1024 : GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;

    /// <summary>The graphics cards that are in it now, the best first. None where AI has only the processor.</summary>
    public static IReadOnlyList<GraphicsCard> Cards { get; internal set; } = RuntimeInformation.ProcessArchitecture == Architecture.X64 ? FindCards() : [];

    /// <summary>What a model finds here with the person's choice.</summary>
    public static AiModel.Computer Here => With(AppSettingsService.Load().AiRunsOn);

    internal static AiModel.Computer With(string choice) => new(Memory, CardFor(choice)?.Memory ?? 0);

    /// <summary>The card for a choice: the best one also when the chosen one is not here now; null for the processor.</summary>
    internal static GraphicsCard? CardFor(string choice) => choice == Processor ? null : Cards.FirstOrDefault(card => card.Name == choice) ?? Cards.FirstOrDefault();

    private static IReadOnlyList<GraphicsCard> FindCards()
    {
        var found = new List<(string Name, long Memory, bool BuiltIn, (int, int, int) Slot)>();
        try
        {
            if (CreateDXGIFactory1(typeof(IDXGIFactory1).GUID, out var factory) != 0) return [];
            const uint software = 2;
            for (uint i = 0; factory.EnumAdapters1(i, out var adapter) == 0; i++)
                if (adapter.GetDesc1(out var card) == 0 && (card.Flags & software) == 0)
                {
                    var (builtIn, slot) = Place(card.Luid);
                    found.Add((card.Description.Trim(), (long)card.DedicatedVideoMemory, builtIn, slot));
                }
        }
        catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException or InvalidCastException) { }
        // Programs that add screens of their own make Windows list a card more than once.
        var cards = found.DistinctBy(card => (card.Name, card.Slot)).ToList();
        return [.. cards.Zip(CardNames.Of([.. cards.Select(card => card.Name)])).OrderBy(x => x.First.BuiltIn).ThenByDescending(x => x.First.Memory).Select(x => new GraphicsCard(x.Second, x.First.Memory))];
    }

    /// <summary>Whether a card is the one built into the processor, and where it sits.</summary>
    private static (bool BuiltIn, (int Bus, int Device, int Function) Slot) Place(long luid)
    {
        const int address = 6, kind = 15, builtIn = 1 << 5;
        var open = new OpenedAdapter { Luid = luid };
        if (D3DKMTOpenAdapterFromLuid(ref open) != 0) return default;
        var slot = new int[3];
        var kinds = new int[1];
        Ask(address, slot);
        Ask(kind, kinds);
        _ = D3DKMTCloseAdapter(ref open.Adapter);
        return ((kinds[0] & builtIn) != 0, (slot[0], slot[1], slot[2]));

        void Ask(int what, int[] answer)
        {
            var pinned = GCHandle.Alloc(answer, GCHandleType.Pinned);
            var question = new AdapterQuestion { Adapter = open.Adapter, What = what, Answer = pinned.AddrOfPinnedObject(), Size = (uint)answer.Length * sizeof(int) };
            _ = D3DKMTQueryAdapterInfo(ref question);
            pinned.Free();
        }
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong kilobytes);

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(in Guid id, out IDXGIFactory1 factory);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTOpenAdapterFromLuid(ref OpenedAdapter adapter);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTQueryAdapterInfo(ref AdapterQuestion question);

    [DllImport("gdi32.dll")]
    private static extern int D3DKMTCloseAdapter(ref uint adapter);

    [StructLayout(LayoutKind.Sequential)]
    private struct OpenedAdapter { public long Luid; public uint Adapter; }

    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterQuestion { public uint Adapter; public int What; public IntPtr Answer; public uint Size; }

    // Only the last method of each is called; the ones before it hold its place.
    [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIFactory1
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        void EnumAdapters(); void MakeWindowAssociation(); void GetWindowAssociation(); void CreateSwapChain(); void CreateSoftwareAdapter();
        [PreserveSig] int EnumAdapters1(uint index, out IDXGIAdapter1 adapter);
    }

    [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIAdapter1
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        void EnumOutputs(); void GetDesc(); void CheckInterfaceSupport();
        [PreserveSig] int GetDesc1(out AdapterDescription description);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct AdapterDescription
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public long Luid;
        public uint Flags;
    }
}
