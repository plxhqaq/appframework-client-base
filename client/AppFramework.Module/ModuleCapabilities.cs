namespace AppFramework.Module
{
    /// <summary>
    /// 模块硬件能力约束（需求4：硬件屏蔽；需求5：通道声明）。
    /// 各 <c>AllowedXxxTypeIds</c> 为 null 表示不限制；非 null 时工位设置页只允许选择集合内的硬件实现。
    /// 空集 = 本模块不使用该类硬件，工位设置页不显示对应选择项。
    /// Android 设备为例外：必须显式声明非空白名单，null/空集均不显示、不自动绑定。
    /// </summary>
    public sealed class ModuleCapabilities
    {
        /// <summary>允许的采集器类型标识集合（null = 不限制；空集 = 不使用采集器，隐藏选择项）</summary>
        public IReadOnlySet<string>? AllowedCollectorTypeIds { get; init; }

        /// <summary>允许的 PLC 类型标识集合（null = 不限制；空集 = 不使用 PLC，隐藏选择项）</summary>
        public IReadOnlySet<string>? AllowedPlcTypeIds { get; init; }

        /// <summary>允许的扫码枪类型标识集合（null = 不限制；空集 = 不使用扫码枪，隐藏选择项）</summary>
        public IReadOnlySet<string>? AllowedScanTypeIds { get; init; }

        /// <summary>允许的仪器类型标识集合（null = 不限制；空集 = 不使用仪器，隐藏选择项）</summary>
        public IReadOnlySet<string>? AllowedInstrumentTypeIds { get; init; }

        /// <summary>
        /// 允许的 Android 设备类型标识集合。与仪器的 null/空集语义不同：只有非空白名单才使用 Android 设备；
        /// null/空集均不显示绑定项，也不会自动绑定或回退首台。
        /// </summary>
        public IReadOnlyList<string>? AllowedAndroidDeviceTypeIds { get; init; }

        /// <summary>
        /// 允许的伺服压机类型标识集合（null = 不限制；空集 = 不使用伺服压机，隐藏选择项）。
        /// 与其余四类一致：只有伺服压机模块赋白名单，其余模块得留默认 null（不限制）。
        /// </summary>
        public IReadOnlySet<string>? AllowedServoPressTypeIds { get; init; }

        /// <summary>模块所需通道角色声明（工位设置页据此渲染通道选择并在保存时校验）</summary>
        public IReadOnlyList<ChannelRoleDescriptor> Channels { get; init; } = [];

        /// <summary>
        /// 本模块是否使用采集器通道（允许采集器类型为空集或未声明通道角色时 = false）。
        /// 工位绑定派生与设置页回填共用此判定：不使用时不得回退到首个采集器，
        /// 否则切换测试类型后旧模块的残留绑定会被复活，误占其他工位正在使用的硬件。
        /// </summary>
        public bool UsesCollectorChannels => AllowedCollectorTypeIds is not { Count: 0 } && Channels.Count > 0;

        /// <summary>本模块是否使用 PLC（允许类型为空集时 = false）</summary>
        public bool UsesPlc => AllowedPlcTypeIds is not { Count: 0 };

        /// <summary>本模块是否使用仪器（允许类型为空集时 = false）</summary>
        public bool UsesInstrument => AllowedInstrumentTypeIds is not { Count: 0 };

        /// <summary>
        /// 本模块是否显示 Android 设备绑定项。Android 为显式 opt-in：null、空集或仅空白标识均不显示，
        /// 不得沿用其它硬件的「null = 不限制」语义。
        /// </summary>
        public bool ShowsAndroidDevice => AllowedAndroidDeviceTypeIds is { Count: > 0 }
            && AllowedAndroidDeviceTypeIds.Any(typeId => !string.IsNullOrWhiteSpace(typeId));

        /// <summary>Android 设备类型是否被当前模块显式允许（比较忽略大小写）。</summary>
        public bool IsAndroidDeviceTypeAllowed(string typeId)
            => ShowsAndroidDevice && AllowedAndroidDeviceTypeIds!.Any(
                allowed => string.Equals(allowed, typeId, StringComparison.OrdinalIgnoreCase));

        /// <summary>模块是否允许指定具体仪表类型（比较忽略大小写；null = 不限制）。</summary>
        public bool IsInstrumentTypeAllowed(string typeId)
            => AllowedInstrumentTypeIds is null
                || AllowedInstrumentTypeIds.Contains(typeId, StringComparer.OrdinalIgnoreCase);

        /// <summary>本模块是否使用伺服压机（允许类型为空集时 = false）</summary>
        public bool UsesServoPress => AllowedServoPressTypeIds is not { Count: 0 };
    }

    /// <summary>
    /// 通道角色描述符（模块声明所需的一个通道角色，如 X=主轴位移、Y=力值）。
    /// </summary>
    /// <param name="RoleKey">角色键（稳定标识）</param>
    /// <param name="DisplayNameResKey">显示名国际化资源键</param>
    /// <param name="Required">是否必需（缺必需角色时阻止保存并提示）</param>
    public sealed record ChannelRoleDescriptor(string RoleKey, string DisplayNameResKey, bool Required);
}
