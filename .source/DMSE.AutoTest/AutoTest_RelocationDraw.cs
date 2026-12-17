using Fortified;
using RimWorld;
using System;
using UnityEngine;
using Verse;
using Verse.AI;

namespace DMSE_AutoTest
{
    /// <summary>
    /// 拖車系統 P5（-Only relocation）：實際逐格播放，量車與建築每一格的位移、轉角與拉距，並截圖。
    /// Tow carts P5: plays the move frame by frame, checks that nothing jumps, and takes screenshots for both mounts.
    /// </summary>
    public static partial class AutoTest
    {
        private static Building drawCart, drawLoad;
        private static Pawn drawPawn;
        private static int drawStep, drawFrames, drawShots;
        private static string drawName;
        private static Func<bool> drawUntil;

        private static Vector3 drawLastPuller, drawLastCart, drawLastLoad;
        private static float drawLastCartAngle, drawLastLoadAngle;
        private static bool drawHasLast, drawHadLoad;
        private static float drawMaxCartJump, drawMaxLoadJump, drawMaxTurn, drawMaxCartDist, drawMaxLoadDist;
        private static float drawTurned, drawMaxNoseOff;
        private static int drawLoadedFrames, drawLastFrame;
        private static RigStage drawLastStage;

        private static CompProperties_TowCart DrawCartProps => drawCart.GetComp<CompTowCart>().Props;

        /// <summary>每一格呼叫一次；回傳 true = 全部做完。</summary>
        private static bool RelocationDrawFrame()
        {
            if (drawUntil != null)
            {
                if (!drawUntil() && ++drawFrames < 4000)
                {
                    Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
                    if (drawPawn.Spawned) { Find.CameraDriver.SetRootPosAndSize(drawPawn.DrawPos, 9f); }
                    return false;
                }
                Check(drawFrames < 4000, drawName + ": " + "reached the next point", drawFrames + " frames");
                drawUntil = null;
            }
            switch (drawStep++)
            {
                case 0: DrawBegin("Tug", "AutoTest_TowCart", "AutoTest_LoadRequired"); break;
                case 1: DrawPlay(() => DrawStage == RigStage.Fetching && drawFrames > 60); break;
                case 2: DrawShot("empty"); break;
                case 3: DrawPlay(() => DrawStage == RigStage.Loaded && (drawPawn.Position - relocOrigin).x >= 5); break;
                case 4: DrawShot("east"); break;
                case 5: DrawPlay(() => (drawPawn.Position - relocOrigin).z >= 3); break;
                case 6: DrawShot("turning"); break;
                case 7: DrawPlay(() => (drawPawn.Position - relocOrigin).z >= 9); break;
                case 8: DrawShot("north"); drawPawn.drafter.Drafted = true; break;
                case 9: DrawInterrupted(); break;
                case 10: DrawShot("stopped"); break;
                case 11: DrawResume(); break;
                case 12: DrawPlay(() => relocTransit.Entries.Count == 0); break;
                case 13: DrawResults(); DrawBegin("Carry", "AutoTest_TowCartCarry", "AutoTest_LoadRequired"); break;
                case 14: DrawPlay(() => DrawStage == RigStage.Loaded && (drawPawn.Position - relocOrigin).x >= 5); break;
                case 15: DrawShot("east"); break;
                case 16: DrawPlay(() => relocTransit.Entries.Count == 0); break;
                case 17: DrawResults(); DrawBegin("UAV", "DMSE_Building_AircraftTug", "DMSE_UAV_Medium"); break;
                case 18: DrawPlay(() => DrawStage == RigStage.Loaded && (drawPawn.Position - relocOrigin).x >= 5); break;
                case 19: DrawShot("east"); break;
                case 20: DrawPlay(() => (drawPawn.Position - relocOrigin).z >= 4); break;
                case 21: DrawShot("turning"); break;
                case 22: DrawPlay(() => relocTransit.Entries.Count == 0); break;
                case 23: DrawResults(); DrawTugSpots(); break;
                case 24: DrawShot("spots"); break;
                default: return true;
            }
            return false;
        }

        private static RigStage? DrawStage => RelocEntryOf(drawPawn)?.stage;

        private static void DrawBegin(string name, string cartDef, string loadDef)
        {
            Section("Relocation P5: drawing, " + name);
            RelocReset();
            drawCart = RelocSpawn(cartDef, new IntVec3(-6, 0, 0), Rot4.East);
            drawLoad = RelocSpawn(loadDef, IntVec3.Zero, Rot4.East);
            drawPawn = RelocPawn(new IntVec3(-9, 0, 0));
            // 一道牆逼出「先往東、再往北」的直角轉彎。
            for (int z = 2; z <= 11; z++) { GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel), relocOrigin + new IntVec3(6, 0, z), uavMap); }
            for (int x = -12; x < 6; x++) { GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel), relocOrigin + new IntVec3(x, 0, 11), uavMap); }
            drawLoad.GetComp<CompRelocatable>().SetOrder(relocOrigin + new IntVec3(10, 0, 13), Rot4.North);
            if (loadDef == "DMSE_UAV_Medium") { RelocSpawn("DMSE_Building_HangarPad", new IntVec3(10, 0, 13), Rot4.North); } // 只能停在停機坪或跑道頭
            drawName = name;
            drawHasLast = drawHadLoad = false;
            drawMaxCartJump = drawMaxLoadJump = drawMaxTurn = drawMaxCartDist = drawMaxLoadDist = 0f;
            drawTurned = drawMaxNoseOff = 0f;
            drawLoadedFrames = 0;
            RelocStart(drawPawn, drawLoad, "Drawing");
            CloseDialogs();
        }

        private static void DrawSampleIfPlaying()
        {
            if (drawUntil != null) { DrawSample(); }
        }

        private static void DrawPlay(Func<bool> until)
        {
            drawUntil = until;
            drawFrames = 0;
            Find.TickManager.CurTimeSpeed = TimeSpeed.Normal;
        }

        private static void DrawShot(string name)
        {
            CloseDialogs();
            UiShot("reloc_" + drawName.ToLowerInvariant() + "_" + name);
            drawShots++;
            drawHasLast = false;
        }

        private static float Flat(Vector3 a, Vector3 b) => new Vector2(a.x - b.x, a.z - b.z).magnitude;

        /// <summary>和上一格比較。繪製在這之後才更新，所以兩邊都是上一次畫的結果。</summary>
        private static void DrawSample()
        {
            RelocationEntry e = RelocEntryOf(drawPawn);
            if (e == null || e.drawPos == Vector3.zero || float.IsNaN(e.drawAngle)) { drawHasLast = false; return; }
            bool loaded = e.cart != null, tug = loaded && DrawCartProps.mount == TowCartMount.Tug;
            if (tug && float.IsNaN(e.cartAngle)) { drawHasLast = false; return; }
            Vector3 cart = tug ? e.cartPos : e.drawPos, puller = drawPawn.DrawPos;
            float cartAngle = tug ? e.cartAngle : e.drawAngle;
            // 長事件期間測試不會被呼叫，但畫面照畫：只比較相鄰的格。
            if (Time.frameCount - drawLastFrame != 1) { drawHasLast = false; }
            TowCartDrawProps d = DrawCartProps.draw;
            float front = d.Front(drawCart), rear = d.Rear(drawCart);
            // Carry 裝上與放下時，車本來就會移到建築底下。
            if (drawHasLast && (tug || loaded == drawHadLoad || DrawCartProps.mount == TowCartMount.Tug))
            {
                // 扣掉拉的人自己的移動：掉格時大家一起走比較遠，不算跳動。Carry 的車固定在建築上，轉向時會跟著掃。
                float moved = Flat(puller, drawLastPuller);
                drawMaxCartJump = Mathf.Max(drawMaxCartJump, Flat(cart, drawLastCart) - moved);
                float turn = Mathf.Abs(Mathf.DeltaAngle(cartAngle, drawLastCartAngle));
                drawTurned += turn;
                if (turn > 46f)
                {
                    Info("Big turn: " + drawLastCartAngle.ToString("0") + " -> " + cartAngle.ToString("0") + ", frames since last sample " + (Time.frameCount - drawLastFrame) + ", frame time " + Time.deltaTime.ToString("0.000")
                        + ", stage " + drawLastStage + " -> " + e.stage + ", tick " + Find.TickManager.TicksGame + ", pawn " + (drawPawn.Position - relocOrigin));
                }
                drawMaxTurn = Mathf.Max(drawMaxTurn, turn);
                if (loaded && drawHadLoad)
                {
                    drawMaxLoadJump = Mathf.Max(drawMaxLoadJump, Flat(e.drawPos, drawLastLoad) - moved);
                    drawMaxTurn = Mathf.Max(drawMaxTurn, Mathf.Abs(Mathf.DeltaAngle(e.drawAngle, drawLastLoadAngle)));
                }
            }
            // 人的位置比車新一格，容許一格的位移。
            float pullerStep = drawHasLast ? Flat(puller, drawLastPuller) : 0.2f;
            if (tug || !loaded) { drawMaxCartDist = Mathf.Max(drawMaxCartDist, Flat(cart, puller) - pullerStep - front - d.handleLength); }
            // 剛接上時機頭可能朝別處，給它一秒轉過來；車靠太近（還沒拉緊）時不算。
            if (tug && ++drawLoadedFrames > 60)
            {
                float reach = rear + d.loadGap + drawLoad.def.size.z * 0.5f;
                if (Flat(e.drawPos, cart) > reach - 0.05f) drawMaxNoseOff = Mathf.Max(drawMaxNoseOff, Flat(e.drawPos + TowKinematics.Heading(e.drawAngle) * reach, cart));
            }
            if (!tug) { drawLoadedFrames = 0; }
            if (tug) { drawMaxLoadDist = Mathf.Max(drawMaxLoadDist, Flat(e.drawPos, cart) - rear - d.loadGap - drawLoad.def.size.z * 0.5f); }
            drawLastPuller = puller;
            drawLastCart = cart;
            drawLastCartAngle = cartAngle;
            drawLastLoad = e.drawPos;
            drawLastLoadAngle = e.drawAngle;
            drawHadLoad = loaded;
            drawLastFrame = Time.frameCount;
            drawLastStage = e.stage;
            drawHasLast = true;
        }

        private static void DrawInterrupted()
        {
            RelocationEntry e = relocTransit.EntryFor(drawLoad);
            Vector3 load = e.drawPos, cart = e.cartPos;
            float a = e.drawAngle, ca = e.cartAngle;
            TickFor(3);
            relocTransit.MapComponentUpdate();
            Check(e.Interrupted && Flat(load, e.drawPos) < 0.001f && Flat(cart, e.cartPos) < 0.001f && a == e.drawAngle && ca == e.cartAngle, "Interrupted: cart and building stay exactly where they were drawn");
            // 讀檔後的情況：沒有姿態。
            e.drawPos = e.cartPos = Vector3.zero;
            e.drawAngle = e.cartAngle = float.NaN;
            relocTransit.MapComponentUpdate();
            Check(Flat(e.cartPos, e.lastCell.ToVector3Shifted()) < 3f && Flat(e.drawPos, e.cartPos) > 1f && !float.IsNaN(e.drawAngle) && !float.IsNaN(e.cartAngle), "Interrupted without a pose (after loading): both get a sensible place");
            e.drawPos = load;
            e.cartPos = cart;
            e.drawAngle = a;
            e.cartAngle = ca;
        }

        private static void DrawResume()
        {
            drawPawn.drafter.Drafted = false;
            Job job = RelocGiver.NonScanJob(drawPawn);
            Check(job != null, "Picked up again");
            if (job != null) { drawPawn.jobs.StartJob(job, JobCondition.InterruptForced); }
            drawHasLast = false;
        }

        /// <summary>1x2 的牽引車停進 1x2 停放點，四個方向占地都要完全重合。</summary>
        private static void DrawTugSpots()
        {
            Section("Relocation P6: 1x2 tug on its spots");
            RelocReset();
            for (int i = 0; i < 4; i++)
            {
                Rot4 rot = new Rot4(i);
                IntVec3 at = new IntVec3(i * 4 - 6, 0, 0);
                Building spot = RelocSpawn("DMSE_Building_AircraftTugSpot", at, rot);
                Building tug = RelocSpawn("DMSE_Building_AircraftTug", at + new IntVec3(0, 0, 5), Rot4.North);
                bool can = spot.GetComp<CompTowCartSpot>().CanParkNow(tug.GetComp<CompTowCart>(), out IntVec3 cell);
                Check(can, "A tug can park facing " + rot, cell.ToString());
                if (!can) { continue; }
                tug.DeSpawn();
                GenSpawn.Spawn(tug, cell, uavMap, rot);
                Check(spot.Spawned && tug.OccupiedRect() == spot.OccupiedRect() && tug.OccupiedRect().Area == 2, "It covers the spot exactly", tug.OccupiedRect().ToString());
                RelocSpawn("DMSE_Building_AircraftTugSpot", at + new IntVec3(0, 0, -4), rot);
            }
            drawName = "tug";
            Find.CameraDriver.SetRootPosAndSize((relocOrigin + new IntVec3(0, 0, -2)).ToVector3Shifted(), 9f);
            CloseDialogs();
            waitFrames = 30;
        }

        private static void DrawResults()
        {
            Info("Largest change in one frame beyond the puller: cart " + drawMaxCartJump.ToString("0.00") + ", building " + drawMaxLoadJump.ToString("0.00") + " cells, turn " + drawMaxTurn.ToString("0") + "°; cart turned " + drawTurned.ToString("0") + "° in all; nose off by " + drawMaxNoseOff.ToString("0.00"));
            Check(drawMaxCartJump < 0.1f, "The cart never jumps", drawMaxCartJump.ToString("0.00"));
            Check(drawMaxLoadJump < 0.1f, "The building never jumps", drawMaxLoadJump.ToString("0.00"));
            Check(drawMaxTurn < 46f, "Never turns by more than one direction in a frame", drawMaxTurn.ToString("0"));
            Check(drawTurned >= 90f && drawTurned < 1800f, "The cart turned, without flickering", drawTurned.ToString("0"));
            Check(drawMaxNoseOff < 0.35f, "The nose stays in the tug", drawMaxNoseOff.ToString("0.00"));
            Check(drawMaxCartDist < 0.05f && drawMaxLoadDist < 0.05f, "The links keep their length", drawMaxCartDist.ToString("0.00") + " / " + drawMaxLoadDist.ToString("0.00"));
            Check(RelocAt(drawLoad, new IntVec3(10, 0, 13), Rot4.North) && drawCart.Spawned, "Delivered", RelocPose(drawLoad) + " | " + RelocPose(drawCart));
        }
    }
}
