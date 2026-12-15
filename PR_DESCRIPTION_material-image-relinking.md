# feat(materials): 新增材料影像重連 MCP 工具

## 摘要

新增 `relink_material_images` MCP 工具，透過 MCP 將目前作用中 Revit 文件內遺失的 Material Appearance Asset 貼圖重新指向指定的材料影像資料夾。

工具支援 `dryRun` 預覽模式，會先完整掃描並分類結果，但不修改模型；確認結果後才執行正式重連。

## 使用方式

```json
{
  "folderPath": "D:\\Projects\\Textures",
  "dryRun": true
}
```

- `folderPath`：必要。Revit 所在 Windows 電腦可存取的絕對路徑或 UNC 路徑。
- `dryRun`：選填，預設 `false`。設為 `true` 時只預覽，不保留模型變更。
- 呼叫前若尚未取得路徑，AI 應先要求使用者貼上新的材料影像根資料夾路徑，不猜測路徑。

## 主要行為

- 遞迴掃描指定資料夾及其子資料夾。
- 以完整檔名（包含副檔名）進行不分大小寫比對。
- 有效的絕對路徑或 RVT 相對路徑保持不變。
- 唯一候選自動列入重連；同名多檔只回報衝突，不自動選擇。
- 找不到候選時保留舊值並列入 `Unresolved`。
- 遞迴走訪巢狀 Unified Bitmap，深度上限為 64。
- 多個 Material 共用同一 Appearance Asset 時只處理一次。
- 無法讀取的子資料夾列入 `FolderErrors`，不影響其他資料夾繼續掃描。

## 交易與安全性

- 每個 Appearance Asset 使用獨立 `SubTransaction` 與 `AppearanceAssetEditScope`。
- 新路徑必須通過 `AssetPropertyString.IsValidValue` 才會寫入。
- 單一 Asset 發生例外時只 rollback 該 Asset，其他 Asset 繼續處理。
- `dryRun` 會進入暫時的 editable scope 以取得與正式執行一致的驗證結果，但不設定 Bitmap 值，且逐 Asset 與外層 Transaction 都會 rollback。
- 工具不修改 Additional Render Appearance Paths、不儲存文件，也不同步中央檔。

## 回傳結果

回傳摘要與完整明細，包含：

- `Repaired`
- `Valid`
- `Unresolved`
- `Conflicts`
- `MaterialsWithoutAppearanceAsset`
- `WriteFailures`
- `AssetFailures`
- `FolderErrors`

`Summary.WriteFailures` 與 `Summary.AssetFailures` 分開統計，避免把屬性寫入失敗與整個 Asset 處理失敗混為一談。

## 變更檔案

- `MCP-Server/src/tools/material-graphics-tools.ts`
  - 註冊工具與 `folderPath`／`dryRun` schema。
- `MCP/Core/CommandExecutor.cs`
  - 新增 `relink_material_images` dispatcher case。
- `MCP/Core/Commands/CommandExecutor.MaterialImages.cs`
  - 實作掃描、分類、重連、交易與錯誤回報。
- `domain/material-image-relinking.md`
  - 定義工具操作順序、匹配規則、交易規則與驗收標準。

## 驗證

- [x] MCP Server TypeScript build 通過。
- [x] Revit R22、R23、R24、R25、R26 編譯通過，皆為 0 errors。
- [x] `dryRun` 的 `IsValidValue` 在 editable Appearance Asset 中執行。
- [x] `dryRun` 不設定 Bitmap 值，且逐 Asset／外層 Transaction 均 rollback。
- [ ] Revit 實機重新執行 dry-run，確認修復候選、未找到與衝突分類。
- [ ] Revit 實機正式執行，確認影像路徑寫入與局部 rollback。

## 已知限制

- 只處理目前作用中的 Revit 文件，不處理 Revit Link 內的材料。
- 同名多檔不自動判斷哪一個正確。
- 未儲存文件無法判定 RVT 相對路徑是否有效。
- 本 PR 未包含 `MCP-Server/src/tools/revit-tools.ts` 的 120 秒 timeout 設定，因此目前仍沿用一般工具的 30 秒 timeout；大型模型或大型影像資料夾可能需要後續補上。
