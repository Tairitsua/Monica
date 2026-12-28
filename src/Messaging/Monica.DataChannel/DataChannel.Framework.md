# Monica.DataChannel 架构说明

> 核心包 `Monica.DataChannel` 纳入 Monica 1.0 的 **Stable** 支持范围。可选的 Kafka 传输包 `Monica.DataChannel.Kafka` 和运维工作台 `Monica.DataChannel.UI` 属于 **Labs**。

## 1. 定位

DataChannel 用一条双向 pipeline 连接应用内侧与外部通信端点，并让 transform / monitor middleware 在数据经过时完成转换、观测或统计。

框架的核心边界是“每个宿主拥有自己的通道状态”：

- setup、pipeline builder 与已实例化 channel 不跨宿主共享；
- `IDataChannelManager` 只能看到当前 DI 容器拥有的 channel；
- TCP client、listener 和故障切换状态都绑定当前宿主；
- 宿主停止时释放 endpoint 资源。

## 2. 组件关系

```text
builder.AddMonica(...)
        │
        ▼
AddDataChannel().UseSetup<TSetup>()
        │
        ▼
IDataChannelSetup.Setup(IDataChannelRegistrar)
        │  channels.Add(id, configure, groupId)
        ▼
ChannelPipelineBuilder
        │  materialize once
        ▼
DataChannelRuntime (host singleton)
        ├── IDataChannelManager
        └── DataChannel
              └── ChannelPipeline
                    ├── InnerEndpoint
                    ├── Transform / monitor middleware
                    └── OuterEndpoint
```

### `IDataChannelSetup`

一个宿主只注册一个 setup 实现。setup 的职责是声明 pipeline，不应保存运行期 channel 状态。

```csharp
public sealed class DemoChannelSetup : IDataChannelSetup
{
    public void Setup(IDataChannelRegistrar channels)
    {
        channels.Add("demo", pipeline =>
            pipeline.SetOuterEndpoint(new DefaultEndpointOptions()));
    }
}
```

### `IDataChannelRegistrar`

`Add(...)` 接收三个信息：

| 参数 | 含义 |
|---|---|
| `id` | 当前宿主内唯一的 channel ID。 |
| `configure` | 配置 endpoint 与 middleware 的回调。 |
| `groupId` | 可选分组，用于 `IDataChannelManager.FetchGroup(...)`。 |

以下情况会立即失败：空 ID、重复 ID、缺少 outer endpoint，或在 materialize 完成后继续注册。

### `ChannelPipelineBuilder`

公开配置入口包括：

- `SetInnerEndpoint(...)`
- `SetOuterEndpoint(...)`
- `AddPipeMiddleware<TMiddleware>()`
- `AddPipeMiddleware(params IPipelineMiddleware[])`

outer endpoint 必填；inner endpoint 未设置时使用 `DefaultEndpointOptions`。泛型 middleware 由宿主 DI 创建，直接传入的实例由 setup 明确拥有。

### `IDataChannelManager` 与 `DataChannel`

运行期通过 `IDataChannelManager` 查询 materialized channel：

```csharp
var channel = manager.Fetch("demo");
var group = manager.FetchGroup("imports");
var all = manager.FetchAll();
```

`DataChannel.SendDataFromInnerAsync(...)` 把数据送往 outer endpoint；`SendDataFromOuterAsync(...)` 走相反方向。

## 3. 数据流

`ChannelDataContext.Source` 决定最终目标：

```text
Source = Inner
Inner application → middleware chain → OuterEndpoint

Source = Outer
External provider → middleware chain → InnerEndpoint
```

Transforms run in registration order. The pipeline logs a delivery failure once with the channel and registration IDs, then propagates it to the caller.

## 4. 宿主生命周期

1. `builder.AddMonica(...)` 记录 `AddDataChannel().UseSetup<TSetup>()`。
2. Monica 验证 `ModuleDataChannel` 声明的 `channel-setup` 必需能力；缺少 `UseSetup<TSetup>()` 时启动失败。
3. `app.UseMonica()` 调用 setup，并把注册声明 materialize 为 `DataChannel`。
4. `app.MapMonica()` 映射 provider 与模块贡献的 endpoint。
5. `DataChannelInitializerService` 使用 `InitThreadCount` 限制并行度并初始化 endpoint。
6. graceful shutdown 释放所有 materialized pipeline endpoint。

setup 只在第 3 步持有 registrar；运行期代码不得缓存 registrar 并尝试动态新增 channel。

## 5. Provider 边界

核心包提供默认端点以及 TCP 和 UDP 传输，Kafka 有独立的传输包。

Provider 负责：

- 校验自己的 `CommunicationOptions`；
- 建立或释放外部连接；
- 把外部消息包装成 `ChannelDataContext`；
- 遵守 pipeline 的完成、取消与异常语义。

DataChannel 不替外部系统提供 durability、broker 配置、secret 管理或跨实例协调。生产部署必须根据所选 provider 单独设计这些能力。

### TCP runtime

`TcpConnectionRuntime` 是当前宿主的 singleton，拥有 outbound client、listener、accepted connection group 与 failover state。不同宿主即使复用同名 connection key，也不会共享 socket 或角色状态。

## 6. 运维与安全

Web 宿主通过 `monica.AddDataChannel().UseManagementApi()` 显式开启通道配置、实例状态、异常明细和异常汇总四项只读查询。查询需要 `DataChannel.View` 权限。启停通道、重新初始化和清理异常通过工作台或进程内服务执行。

`AddDataChannelUI()` 提供可选运维页面。`PipelineInfoDisplayMiddlewareBase` 的统计快照可在该页面展示，但不应存放 secret、大对象或高基数字段。

## 7. 配置

| 属性 | 默认值 | 约束 | 影响 |
|---|---:|---|---|
| `InitThreadCount` | `10` | 大于 `0` | 启动时并行初始化 channel 的上限。 |

完整用户文档见 `../Monica.Docs/docs/zh-CN/modules/data-channel/`。
