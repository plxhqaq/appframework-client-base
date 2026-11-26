# HandyControl 3.6.0-rc2 主题键契约（存档）

来源：HandyOrg/HandyControl tag `v3.6.0-rc2`
- `Themes/Basic/Colors/Colors.xaml`（SkinDefault.xaml 仅通过 Source 指向它）
- `Themes/Basic/Brushes.xaml`（由 Theme.xaml 合并链引入；画刷 Color 均为 `DynamicResource` 指向 Colors 键）

> 结论：hc 控件模板引用画刷键（DynamicResource），画刷引用 Color 键（DynamicResource）。
> 因此只要应用级定义了本清单中的 Color 键 + 画刷键（且合并顺序在 hc Theme.xaml 之后），
> 全部 hc 控件即自动使用新色板。

## Color 键（28 + BlurGradientValue）

LightPrimaryColor, PrimaryColor, DarkPrimaryColor,
LightDangerColor, DangerColor, DarkDangerColor,
LightWarningColor, WarningColor, DarkWarningColor,
LightInfoColor, InfoColor, DarkInfoColor,
LightSuccessColor, SuccessColor, DarkSuccessColor,
PrimaryTextColor, SecondaryTextColor, ThirdlyTextColor, ReverseTextColor, TextIconColor,
BorderColor, SecondaryBorderColor, BackgroundColor, RegionColor, SecondaryRegionColor, ThirdlyRegionColor,
TitleColor, SecondaryTitleColor, DefaultColor, DarkDefaultColor,
AccentColor, DarkAccentColor, DarkMaskColor, DarkOpacityColor
（另 `system:UInt32` 键 BlurGradientValue）

## 画刷键（vc3.6 契约，33 个）

LightPrimaryBrush, PrimaryBrush, DarkPrimaryBrush,
PrimaryTextBrush, SecondaryTextBrush, ThirdlyTextBrush, ReverseTextBrush, TextIconBrush,
BorderBrush, SecondaryBorderBrush, BackgroundBrush, RegionBrush, SecondaryRegionBrush, ThirdlyRegionBrush,
TitleBrush, DefaultBrush, DarkDefaultBrush,
LightDangerBrush, DangerBrush, DarkDangerBrush,
LightWarningBrush, WarningBrush, DarkWarningBrush,
LightInfoBrush, InfoBrush, DarkInfoBrush,
LightSuccessBrush, SuccessBrush, DarkSuccessBrush,
AccentBrush, DarkAccentBrush,
DarkMaskBrush, DarkOpacityBrush

注：hc 原版中 PrimaryBrush/DangerBrush/WarningBrush/InfoBrush/SuccessBrush/TitleBrush 为 LinearGradientBrush，
本项目按 Ant Design 扁平规范统一为 SolidColorBrush（TitleBrush 保留渐变）。
