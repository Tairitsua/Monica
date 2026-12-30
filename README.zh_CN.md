# Monica

**让 AI 按团队的方式写 .NET 应用。**

[![Build](https://github.com/Tairitsua/Monica/actions/workflows/unit-tests.yml/badge.svg)](https://github.com/Tairitsua/Monica/actions/workflows/unit-tests.yml) [![NuGet](https://img.shields.io/nuget/vpre/Monica.Core.svg?color=5146df)](https://www.nuget.org/packages/Monica.Core) [![MIT](https://img.shields.io/github/license/Tairitsua/Monica)](LICENSE.txt)

[快速开始](https://monica.dpdns.org/zh-CN/docs/getting-started) · [体验工作台](https://monica.dpdns.org/zh-CN/workbench) · [Agent Skills](https://monica.dpdns.org/zh-CN/skills) · [English](README.md)

Monica 是面向编码 Agent 的开源 .NET 应用框架。你提出需求，Agent 根据项目约定和构件模板落笔。评审时，团队可以用测试检查行为，打开工作台核对运行结果。

> **.NET 10 · 1.0.0-rc.16** · 当前为候选版本，1.0 正式发布前仍可能调整公开契约。

## 先做成一件事

两条路径都可以直接开始，无需安装 Monica Guide 或本地 Skills。

### 给已有 ASP.NET Core 项目加定时任务

打开[定时任务指南](https://monica.dpdns.org/zh-CN/docs/getting-started/recurring-job)，点「交给 Agent」复制完整说明，也可以自己按步骤做。

> 只在开发环境每 30 秒记录一次心跳。调度器使用独立作用域和内存存储，保留现有首页与路由。完成后，在工作台给我看两次成功记录。

引入与项目同版的 `Monica.JobScheduler.UI`，沿用宿主已有的 `AddMonica` 注册点。如果可执行项目里没有 `.razor` 文件，在它的项目文件中设置 `<RequiresAspNetWebAssets>true</RequiresAspNetWebAssets>`，让工作台能加载 Blazor 脚本。

打开 `/jobs/executions`，刷新执行账本。对照终端日志，确认 **Minimal heartbeat** 连续两次成功，时间相隔约 30 秒。重启后内存记录清空。

[定时任务模板](skills/monica-application-building-blocks/references/templates/job.md) · [调度器 Skill](skills/monica-infra-jobs/references/scheduler.md) · [独立运行示例](examples/JobSchedulerMinimal/Program.cs)

### 创建一个小型 HTTP API

使用 .NET 10，在本仓库根目录安装[订单 API 模板](src/Tooling/Monica.Templates)。

```bash
dotnet new install ./src/Tooling/Monica.Templates/templates/monica-orders
cd ..
dotnet new monica-orders --name Acme.Orders
cd Acme.Orders
dotnet run --project Acme.Orders.Api -- --urls http://127.0.0.1:5276
```

按生成的 README 试用 `POST /orders` 和 `GET /orders/{id}`。三个项目分别负责领域状态、HTTP 操作和宿主装配。订单保存在内存中。DTO 先放在角色项目内，有其他调用方需要时再提取共享契约。

### 运行完整参考应用

准备好 .NET 10 SDK，在本仓库根目录启动[订单应用](examples/Monica.ReferenceApplication)。

```bash
dotnet run --project examples/Monica.ReferenceApplication/src/AppHost/Monica.Reference.Api --launch-profile Manual
```

打开[订单页](http://localhost:5275/orders)，审批 `MON-1002`。刚启动的示例有两张草稿，审批后应从 **2 张变成 1 张**。刷新页面，确认审批结果仍在。重启应用会重置示例数据。

[跟着一笔订单读代码](https://monica.dpdns.org/zh-CN/docs/getting-started/orders) · [用 .NET 模板创建宿主](src/Tooling/Monica.Templates) · [在浏览器里试用](https://monica.dpdns.org/zh-CN/workbench)

## 明天把报表拆出去，调用方要改吗？

订单应用需要统计草稿数量。[订单查询接口](examples/Monica.ReferenceApplication/src/Shared/Platform.Protocol/Domains/Ordering/IOrderingQueryApi.cs)要求在已激活的报表角色上执行这项查询。

```csharp
[ApplicationContract(ReferenceDomains.Ordering, OperationIntent.Query)]
public interface IOrderingQueryApi
{
    [Operation(Placement = OperationPlacement.ActiveOwner)]
    Task<Result<OrderBacklogDto>> GetOrderBacklogAsync(CancellationToken cancellationToken = default);
}
```

合并或拆分部署时，[调用方](examples/Monica.ReferenceApplication/src/Domains/Ordering/Roles.Ordering/DomainServices/DomainServiceOrderBacklog.cs)都注入 `IOrderingQueryApi`。[报表查询处理器](examples/Monica.ReferenceApplication/src/Domains/Ordering/Roles.Ordering.Reporting/Queries/QueryHandlerGetOrderBacklog.cs)声明 `Ordering.ReadBacklog` 权限。这个方法没有 `[PublicHttp]`，因此只支持本地和经认证的内部调用，公开 API 文档中看不到它。

宿主配置好角色、接收端、传输和调用方信任后，可以用[行为测试](tests/Test.Monica.Reference.Api/Composition/InternalOperationTests.cs)核对三条路径。

| 部署与事务条件 | 可以验证的结果 |
| --- | --- |
| 报表角色在本地 | 进程内执行，出站调用 0 次。 |
| 报表角色在另一台宿主 | 报表端收到 1 次调用，分别检查调用方准入和业务权限。 |
| 已有共享物理事务 | 必须跨进程的调用在发送前被拒绝，出站调用 0 次。 |

在仓库根目录另开终端运行测试。

```bash
dotnet test tests/Test.Monica.Reference.Api --filter FullyQualifiedName~InternalOperationTests
```

通信方式由宿主选择。当前远程实现使用 HTTP，gRPC 已预留，适配器尚未提供。独立提交的远程操作无法随调用方事务一起回滚。

[模拟拆分部署](https://monica.dpdns.org/zh-CN/docs/guides/split-reporting) · [理解事务边界](https://monica.dpdns.org/zh-CN/blog/transaction-boundaries) · [从 Service Weaver 谈设计取舍](https://monica.dpdns.org/zh-CN/blog/service-weaver)

## 打开工作台，看看系统怎么运行

[![观看 54 秒的 Monica 运维工作台演示](https://raw.githubusercontent.com/Tairitsua/Monica/dda9bd982a0aa48e862eb37b39abc1316d6cb39a/.github/media/tour-poster.webp)](https://monica.dpdns.org/demo/media/tour.html?film=readme&lang=zh)

打开正在运行的 Monica 应用，沿着[模块依赖图](https://monica.dpdns.org/demo?view=/modules/dependencies&lang=zh)查依赖，在[构件目录](https://monica.dpdns.org/demo?view=/building-blocks/catalog&lang=zh)找到请求处理器，或查看[任务执行记录](https://monica.dpdns.org/demo?view=/jobs/executions&lang=zh)。

公开运维工作台只读。你可以在自己的会话中[创建并批准订单](https://monica.dpdns.org/demo?view=/showcase/orders&lang=zh)，定时检查只处理共享示例订单。在自己的宿主中启用工作台时，请先配置访问权限。

## 把团队约定留在项目里

- 写下领域边界、角色分工和项目约定。[应用 Skill](skills/monica-application/SKILL.md) 会引导 Agent 先读这些内容。
- 选一份[构件模板](https://monica.dpdns.org/zh-CN/templates)，对照项目里的相邻实现，再用[行为测试](skills/monica-application-unit-testing/SKILL.md)验证改动。
- [Skills 原文](skills/)可以直接读。团队需要固定版本或离线使用时，再[配置 Monica Guide](https://monica.dpdns.org/zh-CN/docs/getting-started/agent-setup)。

## 包与社区

[Stable 包](https://monica.dpdns.org/zh-CN/modules)是 1.0 的主要支持范围，集成适配器按需引入，Labs 仍会快速变化。发布第三方包前可以查阅[扩展开发](skills/monica-third-party-module-development/SKILL.md)和[品牌规范](BRANDING.md)。

[文档](https://monica.dpdns.org/zh-CN) · [只读 API](https://api.monica.dpdns.org/) · [更新日志](CHANGELOG.md) · [参与贡献](CONTRIBUTING.md) · [问题反馈](https://github.com/Tairitsua/Monica/issues) · [讨论](https://github.com/Tairitsua/Monica/discussions) · [安全](SECURITY.md)

Monica 使用 [MIT 许可证](LICENSE.txt)。根据[模板生成物额外授权](TEMPLATE-OUTPUT-LICENSE.md)，你可以在商业或闭源应用中分发授权范围内的模板代码和生成代码，无需为这部分代码附上 Monica 的版权和许可声明。项目历史与第三方组件说明见[第三方声明](THIRD-PARTY-NOTICES.md)。
