# Combat Extended 支持評估（1.7）

版本：2.2｜日期：2026-12-28｜狀態：依實作現況改寫

實作狀態：**已實作**（2026-11-23，對本機 CE 1.7 `modVersion 17.0`）；C# 部分 2026-11-26 搬進 FFF 的 `FortifiedCE`。只做過載入測試與單項爆炸／禁射測試，砲塔實戰未完整驗證。

§2–§4 是 2026-11-20 依 CE **1.6.7.4.0** 反編譯做的評估，保留作背景；§0 是實際做法。原始完整評估在 `docs/_archive/`。

## 0. 現況（實作）

| 部分 | 位置 | 內容 |
|---|---|---|
| 掛鉤 | FFF `Fortified.CombatCompat`（`ICombatCompat`，原版時 `Active == null`） | 砲塔朝向、彈匣查詢／消耗／自動裝填、CE 砲彈發射、沒有地圖的據點的砲擊結算、NPC 彈匣補給 |
| CE 實作 | FFF `_Sources/FortifiedCE/Aerospace/`（namespace `FortifiedCE`，1.7 限定） | `CECombatCompat`、`MissileExplosionCE`＋`ModExtension_CEExplosion`、`Patch_HostilityComp_MissileRetaliation`（陣地被砲擊時導彈還擊）、`Building_WorldArtilleryCE` 與子類 `Building_LongRangeGunCE`、`Building_HeavyMortarCE` |
| XML | DMSE `1.7/CE/`（`IfModActive` CE 才載入） | 彈藥、砲塔與武器補丁、`Missiles_CE.xml`（每種彈體的貫穿與破片）、`MissileRange_CE.xml`（對地導彈射程加成）；類別寫 `FortifiedCE.*` |
| 舊存檔對照 | FFF `1.7/CE/Defs/FFF_CERenames.xml` | 原 `DMSE.CE` 型別 |

- **超視距火砲**：Empero 與重迫擊砲在 CE 下換成 CE 砲塔子類，隱藏 CE 自己的 `Command_ArtilleryTarget`，世界射擊只走 FFF。彈源是 CE 彈匣，缺彈時等待而不是取消。舊存檔裡的這兩種建築要重建。
- **導彈爆炸**：所有導彈爆炸與直擊都經過 `MissileExplosion.Do`／`DirectArmorPenetration`；CE 下改用 `GenExplosionCE`，加上依 155 mm 比例縮放的破片。17 種彈體的貫穿 = clamp(48·√炸藥公斤, 62, 320)，破片 = 20·√破片金屬公斤（上限 60 大／120 小），依據寫在 `Missiles_CE.xml` 的註解。
- **CIWS 與砲塔彈藥**：CE 下 DMSE 砲塔都不留 `CompRefuelable`；CIWS 用 CE 彈匣（每發消耗 `fuelPerShot` 發）。
- **禁射**：`TurretHoldFireUtility.HoldingFire` 同時管 CIWS、攔截彈發射器與世界火砲（原版與 CE 都適用）。
- **已知限制**：CE 的玩家砲塔生成時彈匣是空的；CE 的 `MergeExplosions` 會把同格同時的爆炸傷害相加（CE 的設計）。

## 1. 結論

| # | 子系統 | 現況 | 處置 |
|---|---|---|---|
| A | 對地砲塔（老炮／千禧年／Vulcan／Squall／Dawnblade） | 已可用 | XML `MakeGunCECompatible`（`1.7/CE/Patches/Buildings/GenerationTurrets_CE.xml`） |
| B | 無人砲塔補彈（千禧年） | 能開火，打完 300 發不會補 | 需相鄰 `Building_AutoloaderCE`；寫進描述與補丁註解 |
| C | 野戰防空砲內部機砲 | **已改架構**（2026-10-24，見 §3） | CE 下靠相鄰 autoloader 補彈 |
| D | CIWS ↔ 來襲物 | 兩套防空互不相認 | 見 [CE 整合方案](CE整合_導彈與超視距火砲.md) §3、§5 |
| E | 戰鬥部爆炸 | 吃得到 CE 護甲，沒有 CE 爆壓／破片模型 | 可選：偵測到 CE 時改走 `GenExplosionCE`（1–2 人日） |
| F | 單兵防空具 | 可用，不吃 CE 後座／瞄準 | 不做（CE 單一 ammo class 與多戰鬥部設計衝突） |
| G | 服裝護甲 | 已補 `Bulk/WornBulk` | — |

CE 不管的子系統：BVR 世界層、導彈飛行、組裝、發射架、氣密／重力、打擊 UI。問題集中在傷害／彈藥／攔截的介面。

## 2. 反編譯事實

- **CE 砲塔鏈**：`Building_TurretGunCE.MakeGun()` 從 `turretGunDef` 生 gun，取 `CompAmmoUser`。只要建築是 `Building_TurretGunCE` 且 gun 有 `CompAmmoUser` 就自動接管。`AmmoInjector` 只注入配方／工作台／交易，**不會**自動幫 mod 槍接彈藥。
- **CE 補彈**：`TryOrderReload` 要求 `CompMannable.MannedNow`；否則只走 `TryReloadViaAutoLoader`（相鄰 `Building_AutoloaderCE`）。`CompTurretGun` 路徑完全沒有補彈。
- **DMSE 爆炸吃 CE 護甲**：CE transpile `DamageWorker_AddInjury.ApplyDamageToPart`，把 `ArmorUtility.GetPostArmorDamage` 換成 `ArmorUtilityCE.GetAfterArmorDamage`，任何 DamageInfo 打 pawn 都重算。對建築的傷害未走 CE 管線。
- **CE CIWS 的 verb 看不到 DMSE 導彈**，攔截改由 `CEPointDefenseEffector` 走 FFF 末端防禦（[CE 整合方案](CE整合_導彈與超視距火砲.md) §5）：`VerbCIWSProjectile` 只取 `.OfType<ProjectileCE>()`，`VerbCIWSSkyfaller` 只取 `Skyfaller`；`Projectile_MissileIncoming` 是原版 `Projectile` 子類。DMSE 我方的視覺 skyfaller 會被看見，但同陣營過濾掉。
- **Harmony 無方法級重疊**。行為耦合：`CompApparelReloadable.ReloadFrom`（只在 CE 化單兵具時撞）；`CompRefuelable.Refuel`（CE 下老炮／千禧年保留 Refuelable，patch 照常）；`SkyfallerMaker.SpawnSkyfaller`（與 CE 的 `CompCIWSImpactHandler` 不衝突）。
- `ThingRequestGroup` 索引：CE 硬編碼 (43)、(60) 對應 1.6 列舉；1.7 的 60 = `Projectile`、43 = `ActiveTransporter`。CE 若直接跑在 1.7 上可能指錯——CE 端風險。

## 3. 野戰防空砲架構（2026-10-24 已實作）

原本是 `Building_MissileRack`＋`CompBuildingTurretGun : CompTurretGun`，CE 彈藥鏈接不上。改為：

- `IMissileRack` 介面（`_Fortified-Framework/_Sources/Fortified/Aerospace/MissileSites/IMissileRack.cs`）＋ `CompMissileRackStorage`（`ThingComp, IThingHolder, IStoreSettingsParent`），`Building_MissileRack` 實作同介面；全專案 30 處引用改走介面。`ITab_Storage` 會自己在 comp 找 `IStoreSettingsParent`。
- `CompMissileLauncher.HeldContainer` 先找 comp 再退回 `IThingHolder`。
- 野戰防空砲 def：`thingClass=Building_TurretGun`、`turretGunDef=DMSE_Gun_FieldAirDefense`、`turretTopDrawSize 4`、儲存 comp；維持全自動（不掛 `CompMannable`，否則 `CompAirDefenseDevice.IsOperational` 會讓整座平台隨砲手停擺）。
- CE 補丁：`DMSE_Gun_FieldAirDefense` 套 `MakeGunCECompatible`（`AmmoSet_30x165mm`，彈匣 300、換彈 10 秒）。
- 未驗證：TurretTop 視覺、舊存檔（thingClass 改變）、CE 下 autoloader 補彈手感。

## 4. 不要做

1. 把導彈改成 `ProjectileCE`／接 CE 彈道（等於重寫 BVR，>15 人日，玩家看不出差別）。
2. 把單兵防空具改成 CE apparel 武器。
3. 為 CE 另開 `*_CE` Def 樹；維持「原 def ＋ `1.7/CE` patch」。

## 5. 待辦

- `FortifiedCE` 的 1.7 版已直接對工作坊的 CE 1.7（17.8 以上）編譯，只有 1.6 版仍用 FFF 內附的 `_Sources/CombatExtended.dll`；CE 更新後要重新建置並確認 `Building_TurretGunCE`、`CompAmmoUser`、`GenExplosionCE` 等符號。
- 千禧年彈匣 300 發 vs 原版 600 燃料／1800 發仍待平衡。
- 在遊戲內實際讓 CE 砲塔、CIWS 與世界火砲交戰一輪。

---

## 變更紀錄

| 版本 | 日期 | 內容 |
|---|---|---|
| 1.0（第一版） | 2026-11-20 | 第一版定稿：以既有內容整份回寫，加入版本標記；技術內容未變。 |
| 2.0 | 2026-12-07 | 加入 §0 實作現況（2026-11-23 做法、2026-11-26 C# 搬進 FFF `FortifiedCE`）；§5 改成待辦。 |
| 2.1 | 2026-12-25 | D 項改指向 CE 整合方案。 |
| 2.2 | 2026-12-28 | §5 建置來源更新：1.7 版改對工作坊 CE 編譯。 |
