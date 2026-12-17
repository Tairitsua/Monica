# MoContextMenu 右键菜单组件

使用方式、坐标约定、`OpeningRevision`、回调顺序与键盘行为见[共享右键菜单契约](../../../../../../skills/monica-ui-components/references/visual-components.md#shared-cursor-menus)。组件命名空间为 `Monica.UI.Shared.Components.ContextMenu`。

调用方传入 `MouseEventArgs.PageX` / `PageY`，每次接受右键事件后递增 `OpeningRevision`，在 `OnClose` 中清除 `Visible`。快捷键文字仅作提示。重要操作还应提供可通过键盘访问的常规入口。
