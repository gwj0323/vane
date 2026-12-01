using System.Runtime.InteropServices;
using OpenGCC.Bus;
using OpenGCC.Bus.Payloads;

namespace OpenGCC.Modules.System;

/// <summary>
/// 电源与性能模式 ECU 节点（基于 Windows powrprof.dll）。
/// </summary>
public sealed partial class PowerModeNode : BusNodeBase
{
    private static readonly (Guid Guid, string Name)[] BuiltInSchemes =
    [
        (new Guid("a1841308-3541-4fab-bc81-f71556f20b4a"), "节能"),
        (new Guid("381b4222-f694-41f0-9685-ff5bb260df2e"), "平衡"),
        (new Guid("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c"), "高性能")
    ];

    public override string NodeId => "mod.system.power";
    public override string DisplayName => "电源计划";
    public override string Category => "Power";

    protected override Task OnStartAsync(CancellationToken ct)
    {
        Subscribe(BusArbitrationId.PowerPlanRequestCommand, _ =>
        {
            PublishPlans();
            return Task.CompletedTask;
        });

        Subscribe(BusArbitrationId.PowerPlanSetCommand, frame =>
        {
            if (frame.Payload is PowerPlanSetPayload cmd)
            {
                var guid = cmd.SchemeGuid;
                var ret = PowerSetActiveScheme(IntPtr.Zero, ref guid);
                var matchedName = BuiltInSchemes.FirstOrDefault(s => s.Guid == guid).Name ?? guid.ToString();
                StatusMessage = ret == 0 ? $"已切换电源计划：{matchedName}" : $"切换电源计划失败 (错误码 {ret})";
                Publish(BusArbitrationId.NodeStatusChanged, new NodeStatusPayload(NodeId, DisplayName, ret == 0 ? EcuNodeState.Online : EcuNodeState.Faulted, StatusMessage), BusPriority.Normal, StatusMessage);
                PublishPlans();
            }
            return Task.CompletedTask;
        });

        PublishPlans();
        return Task.CompletedTask;
    }

    private void PublishPlans()
    {
        var active = GetActiveScheme();
        var plans = BuiltInSchemes
            .Select(s => new PowerPlanInfo(s.Guid, s.Name, s.Guid == active))
            .ToList();

        var activeName = plans.FirstOrDefault(p => p.IsActive)?.Name ?? active.ToString();
        StatusMessage = activeName;
        Publish(BusArbitrationId.PowerPlanListReport, plans, BusPriority.Normal, $"当前电源计划: {activeName}");
    }

    private static Guid GetActiveScheme()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var ptr) == 0 && ptr != IntPtr.Zero)
        {
            try
            {
                return Marshal.PtrToStructure<Guid>(ptr);
            }
            finally
            {
                LocalFree(ptr);
            }
        }
        return Guid.Empty;
    }

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [LibraryImport("powrprof.dll")]
    private static partial uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr LocalFree(IntPtr hMem);
}
