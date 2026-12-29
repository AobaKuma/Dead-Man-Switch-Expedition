# 「叛逃者」劇本的遊戲內自動測試（VGE）

開發用工具，不隨模組上傳（`.source/` 在 `.rimignore` 中）。

```powershell
powershell -ExecutionPolicy Bypass -File .source\DMSE.AutoTest\run_autotest.ps1
```

1. 把 harness 建置到 `<RimWorld>\Mods\_DMSE_AutoTest`（沒有 `-dmseautotest` 參數時什麼都不做）。
2. 在 `.source\DMSE.AutoTest\bin\run` 建立隔離的存檔資料夾，只啟用 Harmony、五個 DLC、VE Framework（創意工坊版，本地版沒有 1.7）、VGE、FFF、DMS 本體、DMSE 與 harness。你的模組清單、存檔和設定不會被動到。
3. 以 `-quicktest -dmseautotest` 啟動，把 quick test 換成 DMSE_Deviant（軌道船塢開局），檢查後寫報告並關閉遊戲（約 1 分鐘）。

其他測試組：`-Only <名稱>`（名稱見 `AutoTest.cs` 的 `Update`）。`-CE` 會加載 Combat Extended（工作坊版優先，報告開頭會寫版本與路徑；加 `-LocalCE` 改用 `Mods\CombatExtended`），`-Only cebridge`、`-Only ceshelling`、`-Only ceciws`、`-Only cemarks`、`-Only cetracks` 需要它；測試碼不參考 CE，CE 型別用反射取得。

報告：`.source\DMSE.AutoTest\bin\run\DMSE_AutoTest_Report.txt`。

檢查：軌道開局、船塢結構生成（非投艙退回）、燃料筒倉／小燃料槽／氧氣槽開局加滿、所有 Astrofuel 推進器有燃料、所有氧氣泵接到有氧氣的管網、密閉房間開局已加壓且 30000 tick 後仍保持、殖民者沒有真空傷害、斜角船體（平台船體只在平台上補斜角、平台上的 L 形內角維持直角）、DMSE／FFF／VGE／PipeSystem 沒有錯誤。
