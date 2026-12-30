#nullable enable
using System;
using System.Collections.Generic;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Terraria;
using Terraria.GameInput;
using Terraria.ID;
using Terraria.ModLoader;

namespace TerraMcpBridge;

public sealed class SequenceStep
{
    public int AtMs { get; init; }
    public JsonElement Payload { get; init; }
}

public sealed class AimSpec
{
    public string Mode { get; set; } = "none"; // none | npc | nearest_enemy | nearest_boss | tile | world | velocity
    public int? NpcIndex { get; set; }
    public int? TileX { get; set; }
    public int? TileY { get; set; }
    public bool LeadVelocity { get; set; } = true;
}

public sealed class AiControlState
{
    public bool Active { get; set; }
    public long ExpiresAtMs { get; set; } // 0 = persistent until stopped
    public string Move { get; set; } = "none"; // none | left | right | stop | toward_target | away_from_target | orbit_target
    public float PreferredRangeTiles { get; set; } = 18f;
    public int OrbitDir { get; set; } = 1;
    public long NextOrbitFlipMs { get; set; }

    public bool Jump { get; set; }
    public bool Fly { get; set; }
    public bool DropDown { get; set; }
    public bool Attack { get; set; }
    public bool AltAttack { get; set; }
    public bool UseTileOnce { get; set; }
    public int? InteractTileX { get; set; }
    public int? InteractTileY { get; set; }

    public bool AutoDodge { get; set; }
    public bool AutoHeal { get; set; }
    public float HealThreshold { get; set; } = 0.55f;

    public AimSpec Aim { get; set; } = new();

    // Navigation autopilot
    public string NavMode { get; set; } = "none"; // none | to_tile | to_npc | to_item | kite_boss | explore
    public int NavTargetX { get; set; }
    public int NavTargetY { get; set; }
    public int? NavNpcIndex { get; set; }
    public int? NavItemIndex { get; set; }
    public float NavArrivalRadius { get; set; } = 2.5f;
    public int NavExploreDir { get; set; } = 1;
    public bool NavAutoAttack { get; set; }
    public string LastNavResult { get; set; } = string.Empty;

    // One-shot tick pulses
    public int UseItemPulseTicks { get; set; }
    public int DashTicksRemaining { get; set; }
    public int DashDirection { get; set; } // -1 left, +1 right, 0 set_bonus
    public int GrapplePulseTicks { get; set; }
    public int AutoDodgeJumpTicks { get; set; }
    public bool WasJumpHeld { get; set; }
    public long NextAutoBuffMs { get; set; }
    public long NextAutoBurstMs { get; set; }
    public long NextAutoEscapeMs { get; set; }
    public int? NavAnchorX { get; set; }
    public Queue<string> PendingKeybinds { get; } = new();
    public string? ActiveKeybind { get; set; }
    public int ActiveKeybindTicks { get; set; }

    // Timed action sequence (60-FPS choreography)
    public List<SequenceStep> SequenceSteps { get; } = new();
    public int SequenceIndex { get; set; }
    public long SequenceStartMs { get; set; }
    public int SequenceLengthMs { get; set; }
    public bool SequenceLoop { get; set; }
    public int SequenceLoopsRemaining { get; set; }
    public string SequenceStatus { get; set; } = string.Empty;

    public void ClearSequence()
    {
        SequenceSteps.Clear();
        SequenceIndex = 0;
        SequenceStartMs = 0;
        SequenceLengthMs = 0;
        SequenceLoop = false;
        SequenceLoopsRemaining = 0;
    }

    public void Reset()
    {
        Active = false;
        ExpiresAtMs = 0;
        Move = "none";
        Jump = false;
        Fly = false;
        DropDown = false;
        Attack = false;
        AltAttack = false;
        UseTileOnce = false;
        InteractTileX = null;
        InteractTileY = null;
        AutoDodge = false;
        AutoHeal = false;
        Aim = new AimSpec();
        NavMode = "none";
        NavNpcIndex = null;
        NavItemIndex = null;
        NavAutoAttack = false;
        UseItemPulseTicks = 0;
        DashTicksRemaining = 0;
        GrapplePulseTicks = 0;
        AutoDodgeJumpTicks = 0;
        WasJumpHeld = false;
        NextAutoBuffMs = 0;
        NextAutoBurstMs = 0;
        NextAutoEscapeMs = 0;
        NavAnchorX = null;
        PendingKeybinds.Clear();
        ActiveKeybind = null;
        ActiveKeybindTicks = 0;
        ClearSequence();
    }

    public object DescribeStatus()
    {
        long now = Environment.TickCount64;
        long remaining = ExpiresAtMs > 0 ? Math.Max(0, ExpiresAtMs - now) : -1;
        return new
        {
            active = Active || NavMode != "none" || SequenceSteps.Count > 0,
            move = Move,
            navMode = NavMode,
            navTargetX = NavTargetX,
            navTargetY = NavTargetY,
            navNpcIndex = NavNpcIndex,
            lastNavResult = LastNavResult,
            sequenceActive = SequenceSteps.Count > 0,
            sequenceStep = SequenceIndex,
            sequenceTotalSteps = SequenceSteps.Count,
            sequenceStatus = SequenceStatus,
            attack = Attack,
            altAttack = AltAttack,
            jump = Jump,
            fly = Fly,
            autoDodge = AutoDodge,
            autoHeal = AutoHeal,
            healThreshold = HealThreshold,
            aimMode = Aim.Mode,
            remainingMs = remaining,
        };
    }
}

public class AiControllerPlayer : ModPlayer
{
    public static AiControlState State { get; } = new();

    public static void ResetGlobal() => State.Reset();

    public static void QueueDash(int direction) // -1 = left, +1 = right, 0 = armor set bonus
    {
        State.DashDirection = direction;
        State.DashTicksRemaining = 4;
        State.Active = true;
    }

    public static void QueueKeybind(string keybindName)
    {
        State.PendingKeybinds.Enqueue(keybindName);
        State.Active = true;
    }

    public static void QueueUseItemOnce()
    {
        State.UseItemPulseTicks = 2;
        State.Active = true;
    }

    public static void QueueGrappleOnce()
    {
        State.GrapplePulseTicks = 2;
        State.Active = true;
    }

    public override void SetControls()
    {
        if (Main.dedServ || Main.gameMenu || Player.whoAmI != Main.myPlayer || Player.dead)
            return;

        long now = Environment.TickCount64;

        // 0. Advance active timed sequence before expiration check
        if (State.SequenceSteps.Count > 0)
        {
            long elapsed = now - State.SequenceStartMs;
            while (State.SequenceIndex < State.SequenceSteps.Count &&
                   State.SequenceSteps[State.SequenceIndex].AtMs <= elapsed)
            {
                SequenceStep step = State.SequenceSteps[State.SequenceIndex++];
                AiGameplay.ApplyStepFields(Player, State, step.Payload);
            }

            if (State.SequenceIndex >= State.SequenceSteps.Count && elapsed >= State.SequenceLengthMs)
            {
                if (State.SequenceLoop && State.SequenceLoopsRemaining != 0)
                {
                    if (State.SequenceLoopsRemaining > 0)
                        State.SequenceLoopsRemaining--;
                    State.SequenceIndex = 0;
                    State.SequenceStartMs = now;
                    State.SequenceStatus = "looping";
                }
                else
                {
                    State.ClearSequence();
                    State.SequenceStatus = "completed";
                    if (State.ExpiresAtMs == 0)
                    {
                        // Keep Active true only if ongoing flags remain
                        State.Active = State.Move != "none" && State.Move != "stop" ||
                                       State.Attack || State.AltAttack || State.Jump || State.Fly ||
                                       State.AutoDodge || State.AutoHeal || State.NavMode != "none";
                    }
                }
            }
        }

        if (State.SequenceSteps.Count == 0 &&
            State.ExpiresAtMs > 0 && now >= State.ExpiresAtMs && State.NavMode == "none" &&
            State.DashTicksRemaining <= 0 && State.ActiveKeybindTicks <= 0 &&
            State.PendingKeybinds.Count == 0 && State.UseItemPulseTicks <= 0 && State.GrapplePulseTicks <= 0)
        {
            State.Reset();
            return;
        }
        if (State.SequenceSteps.Count == 0 && State.ExpiresAtMs > 0 && now >= State.ExpiresAtMs && State.NavMode != "none")
        {
            State.LastNavResult = "expired";
            State.Reset();
            return;
        }

        if (!State.Active && State.NavMode == "none")
            return;

        // 1. Auto-heal, auto-mana, and auto-buff reflexes
        if (State.AutoHeal && Player.statLifeMax2 > 0)
        {
            float hpRatio = (float)Player.statLife / Player.statLifeMax2;
            if (hpRatio <= State.HealThreshold && !Player.HasBuff(BuffID.PotionSickness))
            {
                Player.QuickHeal();
            }
        }
        if ((State.NavMode == "kite_boss" || State.AutoHeal) && Player.statManaMax2 > 0 && (State.Attack || State.NavAutoAttack))
        {
            if (Player.statMana < Math.Max(20, (int)(Player.statManaMax2 * 0.2f)) && Player.HeldItem != null && Player.HeldItem.mana > 0)
            {
                Player.QuickMana();
            }
        }
        if (State.NavMode == "kite_boss" && now >= State.NextAutoBuffMs)
        {
            Player.QuickBuff();
            State.NextAutoBuffMs = now + 15000;
        }
        // Auto-queue Calamity Rage / Adrenaline during boss combat (keybind-safe; no-op if unavailable or uncharged)
        if (State.NavMode == "kite_boss" && State.NavAutoAttack && now >= State.NextAutoBurstMs && State.PendingKeybinds.Count == 0)
        {
            NPC? activeBoss = FindBestEnemy(bossOnly: true, maxDistPixels: 3200f);
            if (activeBoss != null && !activeBoss.dontTakeDamage)
            {
                TryQueueModdedKeybind("Rage Mode");
                TryQueueModdedKeybind("Adrenaline Mode");
            }
            State.NextAutoBurstMs = now + 6000;
        }

        // 2. Active keybind pulse (modded skills: Rage, Adrenaline, Relocator, etc.)
        ProcessKeybindPulses();

        // 3. Double-tap dash / armor set bonus pulse
        if (State.DashTicksRemaining > 0)
        {
            ApplyDoubleTapPulse();
            State.DashTicksRemaining--;
        }

        // 4. Resolve aim target first so movement/dodge/grapple can reference it
        Vector2? targetPos = ResolveTargetPosition(out Vector2 targetVel);

        // 5. Autonomous navigation goal (overrides move/jump/fly/attack when active)
        bool navMoveLeft = false;
        bool navMoveRight = false;
        bool navJump = false;
        bool navDrop = false;
        bool navAttack = false;
        if (State.NavMode != "none")
        {
            RunNavigation(now, ref targetPos, ref targetVel, out navMoveLeft, out navMoveRight, out navJump, out navDrop, out navAttack);
        }
        else
        {
            ApplyManualMove(targetPos, out navMoveLeft, out navMoveRight, out navJump, out navDrop);
        }

        // 6. Auto-dodge reflex (also active by default during kite_boss)
        if (State.AutoDodge || State.NavMode == "kite_boss")
        {
            ApplyAutoDodge(ref navMoveLeft, ref navMoveRight, ref navJump, ref navDrop);
        }

        // Apply movement controls
        if (navMoveLeft) Player.controlLeft = true;
        if (navMoveRight) Player.controlRight = true;

        bool wantsJump = navJump || State.Jump || State.Fly || State.AutoDodgeJumpTicks > 0;
        bool grounded = IsGroundedOrOnPlatform();
        if (wantsJump)
        {
            // Terraria requires a 1-tick release edge to re-trigger a jump after landing.
            if (grounded && State.WasJumpHeld && !State.Fly)
            {
                Player.controlJump = false;
                Player.releaseJump = true;
                State.WasJumpHeld = false;
            }
            else
            {
                Player.controlJump = true;
                Player.releaseJump = false;
                State.WasJumpHeld = true;
            }
            if (State.AutoDodgeJumpTicks > 0)
                State.AutoDodgeJumpTicks--;
        }
        else
        {
            State.WasJumpHeld = false;
        }
        if (navDrop || State.DropDown)
        {
            Player.controlDown = true;
            Player.controlDownHold = true;
        }

        // 7. Virtual aim (does not hijack OS cursor) with velocity + gravity arc lead
        if (targetPos.HasValue)
        {
            Vector2 aimWorld = targetPos.Value;
            if (State.Aim.LeadVelocity && Player.HeldItem != null && Player.HeldItem.shoot > 0 && Player.HeldItem.shootSpeed > 1f)
            {
                float dist = Vector2.Distance(Player.Center, aimWorld);
                float travelSec = Math.Clamp(dist / (Player.HeldItem.shootSpeed * 60f), 0f, 1.2f);
                float travelTicks = travelSec * 60f;
                aimWorld += targetVel * (travelTicks * 0.75f);

                // Simple gravity lift for slow arrows / throwing weapons
                bool gravityArc =
                    Player.HeldItem.useAmmo == AmmoID.Arrow ||
                    (Player.HeldItem.shootSpeed < 13f &&
                     (Player.HeldItem.DamageType == DamageClass.Ranged || Player.HeldItem.DamageType == DamageClass.Throwing));
                if (gravityArc)
                {
                    float dropPx = Math.Min(180f, 0.5f * 0.14f * travelTicks * travelTicks);
                    aimWorld.Y -= dropPx;
                }
            }
            ApplyVirtualAim(aimWorld);
        }

        // 8. Tile interaction pulse (chests, doors, NPCs, crafting stations)
        if (State.UseTileOnce && State.InteractTileX.HasValue && State.InteractTileY.HasValue)
        {
            int tx = State.InteractTileX.Value;
            int ty = State.InteractTileY.Value;
            ApplyVirtualAim(new Vector2(tx * 16f + 8f, ty * 16f + 8f));
            Player.tileTargetX = tx;
            Player.tileTargetY = ty;
            Player.controlUseTile = true;
            Player.TileInteractionsCheck(tx, ty);
            State.UseTileOnce = false;
        }

        // 9. Grapple pulse
        if (State.GrapplePulseTicks > 0)
        {
            Player.controlHook = true;
            Player.releaseHook = true;
            if (State.GrapplePulseTicks == 2)
                Player.QuickGrapple();
            State.GrapplePulseTicks--;
        }

        // 10. Attack / Alt-attack / Mining / One-shot item use
        bool wantUse = State.Attack || navAttack || State.UseItemPulseTicks > 0;
        if (State.AltAttack)
        {
            Player.altFunctionUse = 2;
            wantUse = true;
        }

        if (wantUse)
        {
            if (Player.itemAnimation == 0 && Player.HeldItem != null && !Player.HeldItem.autoReuse)
            {
                Player.releaseUseItem = true;
            }
            Player.controlUseItem = true;
            if (State.UseItemPulseTicks > 0)
                State.UseItemPulseTicks--;
        }
    }

    private void ProcessKeybindPulses()
    {
        if (State.ActiveKeybind == null && State.PendingKeybinds.Count > 0)
        {
            State.ActiveKeybind = State.PendingKeybinds.Dequeue();
            State.ActiveKeybindTicks = 3;
        }

        if (State.ActiveKeybind != null && State.ActiveKeybindTicks > 0)
        {
            string key = State.ActiveKeybind;
            if (PlayerInput.Triggers.Current.KeyStatus.ContainsKey(key))
            {
                PlayerInput.Triggers.Current.KeyStatus[key] = true;
                if (State.ActiveKeybindTicks == 3)
                    PlayerInput.Triggers.JustPressed.KeyStatus[key] = true;
            }
            State.ActiveKeybindTicks--;
            if (State.ActiveKeybindTicks <= 0)
            {
                if (PlayerInput.Triggers.Current.KeyStatus.ContainsKey(key))
                    PlayerInput.Triggers.JustReleased.KeyStatus[key] = true;
                State.ActiveKeybind = null;
            }
        }
    }

    private void ApplyDoubleTapPulse()
    {
        // Double-tap cardinal timers: 0 = down, 1 = up, 2 = right, 3 = left
        int dirIdx = State.DashDirection switch
        {
            1 => 2,
            -1 => 3,
            _ => Main.ReversedUpDownArmorSetBonuses ? 1 : 0,
        };

        if (State.DashTicksRemaining == 4)
        {
            Player.doubleTapCardinalTimer[dirIdx] = 12;
            if (dirIdx == 2) Player.controlRight = true;
            else if (dirIdx == 3) Player.controlLeft = true;
            else if (dirIdx == 0) Player.controlDown = true;
            else Player.controlUp = true;
        }
        else if (State.DashTicksRemaining == 3)
        {
            if (dirIdx == 2) Player.releaseRight = true;
            else if (dirIdx == 3) Player.releaseLeft = true;
            else if (dirIdx == 0) Player.releaseDown = true;
            else Player.releaseUp = true;
        }
        else if (State.DashTicksRemaining == 2)
        {
            Player.doubleTapCardinalTimer[dirIdx] = 10;
            if (dirIdx == 2) { Player.controlRight = true; Player.releaseRight = true; }
            else if (dirIdx == 3) { Player.controlLeft = true; Player.releaseLeft = true; }
            else if (dirIdx == 0) { Player.controlDown = true; Player.releaseDown = true; }
            else { Player.controlUp = true; Player.releaseUp = true; }
        }
    }

    private Vector2? ResolveTargetPosition(out Vector2 targetVel)
    {
        targetVel = Vector2.Zero;
        AimSpec aim = State.Aim;
        switch (aim.Mode)
        {
            case "tile":
                if (aim.TileX.HasValue && aim.TileY.HasValue)
                    return new Vector2(aim.TileX.Value * 16f + 8f, aim.TileY.Value * 16f + 8f);
                break;

            case "npc":
                if (aim.NpcIndex.HasValue && aim.NpcIndex.Value >= 0 && aim.NpcIndex.Value < Main.maxNPCs)
                {
                    NPC n = Main.npc[aim.NpcIndex.Value];
                    if (n.active)
                    {
                        targetVel = n.velocity;
                        return n.Center;
                    }
                }
                break;

            case "nearest_boss":
                NPC? boss = FindBestEnemy(bossOnly: true, maxDistPixels: 4000f);
                if (boss != null)
                {
                    targetVel = boss.velocity;
                    return boss.Center;
                }
                break;

            case "nearest_enemy":
                NPC? enemy = FindBestEnemy(bossOnly: false, maxDistPixels: 1600f);
                if (enemy != null)
                {
                    targetVel = enemy.velocity;
                    return enemy.Center;
                }
                break;
        }
        return null;
    }

    private void ApplyManualMove(Vector2? targetPos, out bool left, out bool right, out bool jump, out bool drop)
    {
        left = false;
        right = false;
        jump = false;
        drop = false;

        switch (State.Move)
        {
            case "left":
                left = true;
                break;
            case "right":
                right = true;
                break;
            case "toward_target":
                if (targetPos.HasValue)
                {
                    float dx = targetPos.Value.X - Player.Center.X;
                    float dy = targetPos.Value.Y - Player.Center.Y;
                    if (dx > 24f) right = true;
                    else if (dx < -24f) left = true;
                    if (dy < -48f) jump = true;
                    else if (dy > 48f) drop = true;
                }
                break;
            case "away_from_target":
                if (targetPos.HasValue)
                {
                    float dx = targetPos.Value.X - Player.Center.X;
                    if (dx >= 0f) left = true;
                    else right = true;
                }
                break;
            case "orbit_target":
                if (targetPos.HasValue)
                {
                    long now = Environment.TickCount64;
                    float prefPx = State.PreferredRangeTiles * 16f;
                    float dx = targetPos.Value.X - Player.Center.X;
                    float dy = targetPos.Value.Y - Player.Center.Y;
                    float absDx = Math.Abs(dx);
                    if (absDx < prefPx * 0.65f)
                    {
                        if (dx >= 0f) left = true;
                        else right = true;
                    }
                    else if (absDx > prefPx * 1.35f)
                    {
                        if (dx >= 0f) right = true;
                        else left = true;
                    }
                    else
                    {
                        if (now >= State.NextOrbitFlipMs)
                        {
                            State.OrbitDir = -State.OrbitDir;
                            State.NextOrbitFlipMs = now + 2200;
                        }
                        if (State.OrbitDir >= 0) right = true;
                        else left = true;
                    }
                    if (dy < -96f) jump = true;
                    else if (dy > 140f) drop = true;
                }
                break;
        }
    }

    private void RunNavigation(
        long now,
        ref Vector2? targetPos,
        ref Vector2 targetVel,
        out bool left,
        out bool right,
        out bool jump,
        out bool drop,
        out bool attack)
    {
        left = false;
        right = false;
        jump = false;
        drop = false;
        attack = false;

        Vector2 dest;
        switch (State.NavMode)
        {
            case "to_tile":
                dest = new Vector2(State.NavTargetX * 16f + 8f, State.NavTargetY * 16f + 8f);
                if (Vector2.Distance(Player.Center, dest) <= State.NavArrivalRadius * 16f)
                {
                    State.LastNavResult = $"arrived({State.NavTargetX},{State.NavTargetY})";
                    State.NavMode = "none";
                    return;
                }
                SteerToward(dest, out left, out right, out jump, out drop);
                break;

            case "to_npc":
                if (State.NavNpcIndex.HasValue && State.NavNpcIndex.Value >= 0 && State.NavNpcIndex.Value < Main.maxNPCs)
                {
                    NPC n = Main.npc[State.NavNpcIndex.Value];
                    if (!n.active)
                    {
                        State.LastNavResult = "npc_gone";
                        State.NavMode = "none";
                        return;
                    }
                    dest = n.Center;
                    if (Vector2.Distance(Player.Center, dest) <= State.NavArrivalRadius * 16f)
                    {
                        State.LastNavResult = $"reached_npc({n.FullName})";
                        State.NavMode = "none";
                        return;
                    }
                    SteerToward(dest, out left, out right, out jump, out drop);
                }
                break;

            case "to_item":
                int itemIdx = State.NavItemIndex ?? FindNearestDroppedItem(60f * 16f);
                if (itemIdx < 0 || itemIdx >= Main.maxItems || !Main.item[itemIdx].active || Main.item[itemIdx].stack <= 0)
                {
                    State.LastNavResult = "item_collected_or_missing";
                    State.NavMode = "none";
                    return;
                }
                State.NavItemIndex = itemIdx;
                dest = Main.item[itemIdx].Center;
                SteerToward(dest, out left, out right, out jump, out drop);
                break;

            case "kite_boss":
                NPC? boss = null;
                if (State.NavNpcIndex.HasValue && State.NavNpcIndex.Value >= 0 && State.NavNpcIndex.Value < Main.maxNPCs)
                {
                    NPC candidate = Main.npc[State.NavNpcIndex.Value];
                    if (candidate.active) boss = candidate;
                }
                boss ??= FindBestEnemy(bossOnly: true, maxDistPixels: 4500f);
                // If boss is temporarily invulnerable (SCal hearts/Sepulcher, Providence cocoon), focus damageable adds
                if (boss != null && boss.dontTakeDamage)
                {
                    NPC? vulnAdd = FindBestEnemy(bossOnly: false, maxDistPixels: 2200f, requireVulnerable: true);
                    if (vulnAdd != null && vulnAdd.whoAmI != boss.whoAmI)
                        boss = vulnAdd;
                }
                boss ??= FindBestEnemy(bossOnly: false, maxDistPixels: 1800f);
                if (boss == null)
                {
                    State.LastNavResult = "no_target_left";
                    State.NavMode = "none";
                    return;
                }
                targetPos = boss.Center;
                targetVel = boss.velocity;
                attack = State.NavAutoAttack;

                float prefPx = State.PreferredRangeTiles * 16f;
                float dx = boss.Center.X - Player.Center.X;
                float dy = boss.Center.Y - Player.Center.Y;
                float dist = Vector2.Distance(Player.Center, boss.Center);

                if (dist < prefPx * 0.7f)
                {
                    if (dx >= 0f) left = true;
                    else right = true;
                }
                else if (dist > prefPx * 1.3f)
                {
                    if (dx >= 0f) right = true;
                    else left = true;
                }
                else
                {
                    if (now >= State.NextOrbitFlipMs)
                    {
                        State.OrbitDir = -State.OrbitDir;
                        State.NextOrbitFlipMs = now + 2000;
                    }
                    if (State.OrbitDir >= 0) right = true;
                    else left = true;
                }

                // Soft arena bounds + tall border-wall hazard avoidance (e.g., Yharon flame tornadoes)
                if (!State.NavAnchorX.HasValue)
                    State.NavAnchorX = (int)(Player.Center.X / 16f);
                float arenaHalfPx = Math.Max(70f, State.PreferredRangeTiles * 3.5f) * 16f;
                float anchorDx = Player.Center.X - (State.NavAnchorX.Value * 16f);
                if (anchorDx > arenaHalfPx) { left = true; right = false; State.OrbitDir = -1; }
                else if (anchorDx < -arenaHalfPx) { right = true; left = false; State.OrbitDir = 1; }

                // Keep inside tall stationary vertical hazard projectiles (e.g., Infernado/Flarenado border walls)
                float wallLeft = float.NegativeInfinity;
                float wallRight = float.PositiveInfinity;
                for (int i = 0; i < Main.maxProjectiles; i++)
                {
                    Projectile wp = Main.projectile[i];
                    if (!wp.active || !wp.hostile || wp.damage <= 0) continue;
                    if (wp.height >= 180 && Math.Abs(wp.velocity.X) < 1.2f)
                    {
                        if (wp.Center.X < Player.Center.X && wp.Right.X > wallLeft)
                            wallLeft = wp.Right.X;
                        else if (wp.Center.X > Player.Center.X && wp.Left.X < wallRight)
                            wallRight = wp.Left.X;
                    }
                }
                if (Player.Center.X - wallLeft < 140f) { right = true; left = false; State.OrbitDir = 1; }
                else if (wallRight - Player.Center.X < 140f) { left = true; right = false; State.OrbitDir = -1; }

                // Wing-time budgeting: conserve and touch down to recharge when below 25%
                bool wingLow = Player.wingTimeMax > 0f && Player.wingTime < Player.wingTimeMax * 0.25f && !IsGroundedOrOnPlatform();

                // Vertical spacing: jump/fly to stay near boss altitude, hop over horizontal approaches, or recharge wings
                bool bossApproachingHoriz =
                    Math.Abs(dy) < 110f &&
                    dist < 260f &&
                    ((dx > 0f && boss.velocity.X < -2.2f) || (dx < 0f && boss.velocity.X > 2.2f));
                if (wingLow && dy > -180f)
                {
                    jump = false;
                    drop = true;
                }
                else if (dy < -72f || bossApproachingHoriz || (dist < 180f && Math.Abs(dy) < 72f && (Player.wingTime > 0f || IsGroundedOrOnPlatform())))
                    jump = true;
                else if (dy > 140f)
                    drop = true;

                // Keep clearing obstacles or flip away from tall arena walls
                int moveDir = right ? 1 : (left ? -1 : 0);
                if (moveDir != 0 && HasObstacleAhead(moveDir))
                {
                    if (HasWallAhead(moveDir))
                    {
                        State.OrbitDir = -moveDir;
                        left = State.OrbitDir < 0;
                        right = State.OrbitDir > 0;
                    }
                    else
                    {
                        jump = true;
                    }
                }
                break;

            case "explore":
                if (State.NavExploreDir >= 0) right = true;
                else left = true;
                if (HasObstacleAhead(State.NavExploreDir))
                    jump = true;
                if (HasLavaAhead(State.NavExploreDir))
                {
                    jump = true;
                    State.NavExploreDir = -State.NavExploreDir;
                }
                break;
        }
    }

    private void SteerToward(Vector2 dest, out bool left, out bool right, out bool jump, out bool drop)
    {
        left = false;
        right = false;
        jump = false;
        drop = false;

        float dx = dest.X - Player.Center.X;
        float dy = dest.Y - Player.Center.Y;
        if (dx > 16f) right = true;
        else if (dx < -16f) left = true;

        int dir = right ? 1 : (left ? -1 : 0);
        if (dy < -32f || (dir != 0 && HasObstacleAhead(dir)))
            jump = true;
        if (dy > 48f && Math.Abs(dx) < 160f)
            drop = true;
    }

    private bool HasWallAhead(int dir)
    {
        int checkX = Math.Clamp((int)(Player.Center.X / 16f) + dir * 2, 0, Main.maxTilesX - 1);
        int footY = (int)((Player.position.Y + Player.height) / 16f);
        int solidCount = 0;
        for (int dy = 1; dy <= 5; dy++)
        {
            int ty = Math.Clamp(footY - dy, 0, Main.maxTilesY - 1);
            Tile t = Main.tile[checkX, ty];
            if (t.HasUnactuatedTile && Main.tileSolid[t.TileType] && !Main.tileSolidTop[t.TileType])
                solidCount++;
        }
        return solidCount >= 4;
    }

    private bool IsGroundedOrOnPlatform()
    {
        if (Math.Abs(Player.velocity.Y) < 0.08f)
            return true;

        int leftX = Math.Clamp((int)(Player.position.X / 16f), 0, Main.maxTilesX - 1);
        int rightX = Math.Clamp((int)((Player.position.X + Player.width - 1f) / 16f), 0, Main.maxTilesX - 1);
        int footY = Math.Clamp((int)((Player.position.Y + Player.height + 2f) / 16f), 0, Main.maxTilesY - 1);

        for (int tx = leftX; tx <= rightX; tx++)
        {
            Tile t = Main.tile[tx, footY];
            if (t.HasUnactuatedTile && (Main.tileSolid[t.TileType] || Main.tileSolidTop[t.TileType]))
                return true;
        }
        return false;
    }

    private readonly struct ThreatVector
    {
        public readonly Vector2 Pos;
        public readonly Vector2 Vel;
        public readonly float Radius;
        public readonly float Weight;
        public readonly bool IsProjectile;
        public readonly bool IsBeam;
        public readonly Vector2 BeamDir;
        public readonly float BeamLen;
        public readonly bool IsWormHead;

        public ThreatVector(
            Vector2 pos,
            Vector2 vel,
            float radius,
            float weight,
            bool isProjectile,
            bool isBeam = false,
            Vector2 beamDir = default,
            float beamLen = 0f,
            bool isWormHead = false)
        {
            Pos = pos;
            Vel = vel;
            Radius = radius;
            Weight = weight;
            IsProjectile = isProjectile;
            IsBeam = isBeam;
            BeamDir = beamDir;
            BeamLen = beamLen;
            IsWormHead = isWormHead;
        }
    }

    private static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        Vector2 ab = b - a;
        float lenSq = ab.LengthSquared();
        if (lenSq < 0.0001f) return Vector2.Distance(p, a);
        float t = Math.Clamp(Vector2.Dot(p - a, ab) / lenSq, 0f, 1f);
        return Vector2.Distance(p, a + ab * t);
    }

    private static float ClosestApproachDanger(Vector2 playerPos, Vector2 playerVel, in ThreatVector t, float horizonTicks, out float minDist, out float hitTime)
    {
        if (t.IsBeam && t.BeamLen > 1f)
        {
            // Check future player position against the laser/beam ray segment
            float sampleDist = float.MaxValue;
            float bestT = 0f;
            for (float s = 0f; s <= 18f; s += 6f)
            {
                Vector2 futureP = playerPos + playerVel * s;
                float segD = DistanceToSegment(futureP, t.Pos, t.Pos + t.BeamDir * t.BeamLen);
                if (segD < sampleDist) { sampleDist = segD; bestT = s; }
            }
            minDist = sampleDist;
            hitTime = bestT;
            if (minDist >= t.Radius) return 0f;
            float pen = (t.Radius - minDist) / Math.Max(1f, t.Radius);
            return pen * pen * t.Weight * 1.35f;
        }

        Vector2 relPos = playerPos - t.Pos;
        Vector2 relVel = playerVel - t.Vel;
        float relSpeedSq = relVel.LengthSquared();

        if (relSpeedSq > 0.001f)
            hitTime = Math.Clamp(-Vector2.Dot(relPos, relVel) / relSpeedSq, 0f, horizonTicks);
        else
            hitTime = 0f;

        Vector2 closest = relPos + relVel * hitTime;
        minDist = closest.Length();

        if (minDist >= t.Radius)
            return 0f;

        float penetration = (t.Radius - minDist) / Math.Max(1f, t.Radius);
        float urgency = 1f - (hitTime / Math.Max(1f, horizonTicks)) * 0.55f;
        float score = penetration * penetration * t.Weight * urgency;

        // Penalize moving parallel to a rushing worm head (DoG/Destroyer/Wyrm) so dodging favors perpendicular sidesteps
        if (t.IsWormHead && t.Vel.LengthSquared() > 16f && playerVel.LengthSquared() > 1f)
        {
            Vector2 pDir = Vector2.Normalize(playerVel);
            Vector2 wDir = Vector2.Normalize(t.Vel);
            float alignment = Math.Abs(Vector2.Dot(pDir, wDir));
            score *= (0.75f + alignment * 0.65f);
        }
        return score;
    }

    private void TryQueueModdedKeybind(string name)
    {
        if (State.PendingKeybinds.Count < 4 && !State.PendingKeybinds.Contains(name))
        {
            State.PendingKeybinds.Enqueue(name);
        }
    }

    private void ApplyAutoDodge(ref bool left, ref bool right, ref bool jump, ref bool drop)
    {
        const float ProjScanRadius = 520f;
        const float HorizonTicks = 42f; // ~0.70s lookahead at 60 FPS

        var threats = new List<ThreatVector>(24);
        float nearestImminentDist = float.MaxValue;
        float nearestImminentTti = float.MaxValue;
        Vector2 nearestRelX = Vector2.Zero;
        bool shouldJumpOver = false;
        bool grounded = IsGroundedOrOnPlatform();
        bool canJump = grounded || Player.wingTime > 0f;

        // Threat 1: hostile projectiles (including elongated/laser beam segment geometry)
        int denseProjCount = 0;
        for (int i = 0; i < Main.maxProjectiles; i++)
        {
            Projectile proj = Main.projectile[i];
            if (!proj.active || !proj.hostile || proj.damage <= 0)
                continue;

            float dist = Vector2.Distance(Player.Center, proj.Center);
            bool isElongated =
                (proj.width >= 96 && proj.height <= 40) ||
                (proj.height >= 96 && proj.width <= 40) ||
                (proj.velocity.LengthSquared() > 36f && proj.extraUpdates >= 2 && dist < 900f);
            float maxScan = isElongated ? 950f : ProjScanRadius;
            if (dist > maxScan || dist < 1f)
                continue;

            if (dist < 360f) denseProjCount++;

            ThreatVector tv;
            if (isElongated)
            {
                Vector2 bDir = proj.velocity.LengthSquared() > 0.01f
                    ? Vector2.Normalize(proj.velocity)
                    : (proj.width >= proj.height ? Vector2.UnitX : Vector2.UnitY);
                float bLen = Math.Max(Math.Max(proj.width, proj.height), 480f);
                float bRad = Math.Min(proj.width, proj.height) * 0.55f + 44f;
                tv = new ThreatVector(proj.Center, Vector2.Zero, bRad, 4.5f, true, isBeam: true, beamDir: bDir, beamLen: bLen);
            }
            else
            {
                float hitRadius = Math.Max(proj.width, proj.height) * 0.55f + 56f;
                tv = new ThreatVector(proj.Center, proj.velocity, hitRadius, 3.0f, true);
            }

            float danger = ClosestApproachDanger(Player.Center, Player.velocity, tv, HorizonTicks, out float minDist, out float tti);
            if (danger <= 0f && dist > 110f)
                continue;

            threats.Add(tv);

            Vector2 toPlayer = Player.Center - proj.Center;
            if (!isElongated && dist < 300f && Math.Abs(toPlayer.Y) < 92f && Math.Abs(proj.velocity.X) > Math.Abs(proj.velocity.Y) * 1.15f && tti < 30f)
            {
                shouldJumpOver = true;
            }

            if (minDist < tv.Radius && tti < nearestImminentTti)
            {
                nearestImminentTti = tti;
                nearestImminentDist = isElongated ? minDist : dist;
                nearestRelX = toPlayer;
            }
        }
        bool microDodge = denseProjCount >= 5;
        if (microDodge)
            shouldJumpOver = false;

        // Threat 2: close contact enemies & dashing bosses
        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC npc = Main.npc[i];
            if (!npc.active || npc.friendly || npc.townNPC || npc.damage <= 0)
                continue;

            float dist = Vector2.Distance(Player.Center, npc.Center);
            bool isWormHead = npc.aiStyle == 6 && npc.realLife == -1;
            float dangerRadius = Math.Max(npc.width, npc.height) * 0.7f + (isWormHead ? 210f : 165f);
            if (dist > dangerRadius + 160f || dist < 1f)
                continue;

            float weight = isWormHead ? 6.0f : (npc.boss ? 4.2f : 2.6f);
            var tv = new ThreatVector(npc.Center, npc.velocity, dangerRadius, weight, false, isWormHead: isWormHead);
            float danger = ClosestApproachDanger(Player.Center, Player.velocity, tv, HorizonTicks, out float minDist, out float tti);
            if (danger <= 0f && dist > dangerRadius)
                continue;

            threats.Add(tv);

            Vector2 toPlayer = Player.Center - npc.Center;
            if (dist < dangerRadius * 1.05f && Math.Abs(toPlayer.Y) < 100f && canJump)
            {
                shouldJumpOver = true;
            }

            if (minDist < dangerRadius && tti < nearestImminentTti)
            {
                nearestImminentTti = tti;
                nearestImminentDist = dist;
                nearestRelX = toPlayer;
            }
        }

        if (threats.Count == 0)
            return;

        // Acceleration-aware horizontal speed so low-mobility starter gear stays realistic
        float maxH = Math.Max(5.5f, Math.Abs(Player.maxRunSpeed) * 1.1f);
        float baseH = microDodge
            ? Math.Min(3.4f, maxH)
            : Math.Min(maxH, Math.Max(4.2f, Math.Abs(Player.velocity.X) + 3.5f));
        float jumpV = canJump ? -8.5f : 0f;
        float dropV = grounded ? 2.5f : 7.5f;

        (bool l, bool r, bool j, bool d, Vector2 vel)[] candidates =
        {
            (left, right, jump, drop, new Vector2(right ? baseH : (left ? -baseH : 0f), jump ? jumpV : (drop ? dropV : Player.velocity.Y))),
            (true,  false, false, false, new Vector2(-baseH, Math.Min(Player.velocity.Y, 2f))),
            (false, true,  false, false, new Vector2( baseH, Math.Min(Player.velocity.Y, 2f))),
            (true,  false, true,  false, new Vector2(-baseH, jumpV)),
            (false, true,  true,  false, new Vector2( baseH, jumpV)),
            (false, false, true,  false, new Vector2(0f, jumpV)),
            (true,  false, false, true,  new Vector2(-baseH, dropV)),
            (false, true,  false, true,  new Vector2( baseH, dropV)),
            (false, false, false, true,  new Vector2(0f, dropV)),
        };

        float currentScore = float.MaxValue;
        int bestIdx = 0;
        float bestScore = float.MaxValue;

        for (int c = 0; c < candidates.Length; c++)
        {
            if (candidates[c].j && !canJump)
                continue;

            float score = 0f;
            for (int t = 0; t < threats.Count; t++)
            {
                score += ClosestApproachDanger(Player.Center, candidates[c].vel, threats[t], HorizonTicks, out _, out _);
            }

            // Slight preference to preserve current intent when danger is tied,
            // and bonus for hopping over horizontal rushes/projectiles.
            if (c == 0)
            {
                score -= 0.08f;
                currentScore = score;
            }
            if (shouldJumpOver && candidates[c].j)
                score -= 0.25f;

            if (score < bestScore)
            {
                bestScore = score;
                bestIdx = c;
            }
        }

        // Only override navigation when a meaningful threat exists or a jump-over helps
        if (currentScore > 0.05f || shouldJumpOver)
        {
            var pick = candidates[bestIdx];
            left = pick.l;
            right = pick.r;
            jump = pick.j;
            drop = pick.d;

            if (jump)
            {
                drop = false;
                if (State.AutoDodgeJumpTicks <= 0 && canJump)
                    State.AutoDodgeJumpTicks = shouldJumpOver ? 16 : 12;
            }
        }

        // Trigger shield/accessory dash ONLY in a direction verified to reduce total threat score
        // In dense bullet-hell micro-dodge mode, only dash if an unavoidable hit is imminent (< 8 ticks)
        bool dashAllowed = !microDodge || nearestImminentTti < 8f;
        if (dashAllowed && (nearestImminentDist < 145f || nearestImminentTti < 12f) && State.DashTicksRemaining <= 0 && Player.dashDelay == 0)
        {
            float dashLeftScore = 0f;
            float dashRightScore = 0f;
            Vector2 dashLeftVel = new Vector2(-14f, Player.velocity.Y * 0.5f);
            Vector2 dashRightVel = new Vector2(14f, Player.velocity.Y * 0.5f);
            for (int t = 0; t < threats.Count; t++)
            {
                dashLeftScore += ClosestApproachDanger(Player.Center, dashLeftVel, threats[t], HorizonTicks, out _, out _);
                dashRightScore += ClosestApproachDanger(Player.Center, dashRightVel, threats[t], HorizonTicks, out _, out _);
            }

            float bestDashScore = Math.Min(dashLeftScore, dashRightScore);
            if (bestDashScore < bestScore - 0.15f)
            {
                State.DashDirection = dashLeftScore < dashRightScore ? -1 : 1;
                State.DashTicksRemaining = 4;
            }
        }

        // Last-resort Normality Relocator / emergency escape when boxed in with high unavoidable danger
        long nowMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (bestScore > 2.2f && nearestImminentTti < 14f && nowMs >= State.NextAutoEscapeMs && !Player.HasBuff(BuffID.ChaosState))
        {
            TryQueueModdedKeybind("Normality Relocator");
            State.NextAutoEscapeMs = nowMs + 8000;
        }
    }

    private void ApplyVirtualAim(Vector2 worldPos)
    {
        bool isTileAim = State.Aim.Mode == "tile" || State.UseTileOnce;
        Vector2 screen;
        int margin;
        if (isTileAim)
        {
            screen = worldPos - Main.screenPosition;
            margin = 16;
        }
        else
        {
            // Keep combat cursor projected along the aim ray at a comfortable viewport radius
            // so attacks never fail to register against screen edges, hotbar, or minimap.
            Vector2 delta = worldPos - Player.Center;
            float dist = delta.Length();
            if (dist > 1f)
            {
                float targetRadius = Math.Clamp(dist, 120f, 280f);
                worldPos = Player.Center + delta * (targetRadius / dist);
            }
            screen = worldPos - Main.screenPosition;
            margin = Math.Min(96, Math.Min(Main.screenWidth, Main.screenHeight) / 6);
        }

        int maxW = Math.Max(margin + 1, Main.screenWidth - margin);
        int maxH = Math.Max(margin + 1, Main.screenHeight - margin);
        int sx = Math.Clamp((int)screen.X, margin, maxW);
        int sy = Math.Clamp((int)screen.Y, margin, maxH);
        Main.mouseX = sx;
        Main.mouseY = sy;
        PlayerInput.MouseX = sx;
        PlayerInput.MouseY = sy;
        Player.tileTargetX = Math.Clamp((int)(worldPos.X / 16f), 0, Main.maxTilesX - 1);
        Player.tileTargetY = Math.Clamp((int)(worldPos.Y / 16f), 0, Main.maxTilesY - 1);
        Player.direction = worldPos.X >= Player.Center.X ? 1 : -1;
    }

    private bool HasObstacleAhead(int dir)
    {
        int tx = (int)(Player.Center.X / 16f) + dir * 2;
        int tyFeet = (int)(Player.Bottom.Y / 16f) - 1;
        int tyBody = tyFeet - 1;
        if (tx < 1 || tx >= Main.maxTilesX - 1 || tyBody < 1 || tyFeet >= Main.maxTilesY - 1)
            return false;

        Tile t1 = Main.tile[tx, tyFeet];
        Tile t2 = Main.tile[tx, tyBody];
        return (t1.HasTile && Main.tileSolid[t1.TileType] && !Main.tileSolidTop[t1.TileType]) ||
               (t2.HasTile && Main.tileSolid[t2.TileType] && !Main.tileSolidTop[t2.TileType]);
    }

    private bool HasLavaAhead(int dir)
    {
        int tx = (int)(Player.Center.X / 16f) + dir * 3;
        int ty = (int)(Player.Bottom.Y / 16f) + 1;
        if (tx < 1 || tx >= Main.maxTilesX - 1 || ty < 1 || ty >= Main.maxTilesY - 2)
            return false;

        Tile t = Main.tile[tx, ty];
        Tile tBelow = Main.tile[tx, ty + 1];
        return (t.LiquidAmount > 0 && t.LiquidType == LiquidID.Lava) ||
               (tBelow.LiquidAmount > 0 && tBelow.LiquidType == LiquidID.Lava);
    }

    private NPC? FindBestEnemy(bool bossOnly, float maxDistPixels, bool requireVulnerable = false)
    {
        NPC? bestVuln = null;
        float bestVulnDist = maxDistPixels;
        NPC? bestAny = null;
        float bestAnyDist = maxDistPixels;

        for (int i = 0; i < Main.maxNPCs; i++)
        {
            NPC n = Main.npc[i];
            if (!n.active || n.friendly || n.townNPC || n.lifeMax <= 5 || n.immortal)
                continue;
            if (bossOnly && !n.boss)
                continue;
            float d = Vector2.Distance(Player.Center, n.Center);
            if (!n.dontTakeDamage && d < bestVulnDist)
            {
                bestVulnDist = d;
                bestVuln = n;
            }
            if (d < bestAnyDist)
            {
                bestAnyDist = d;
                bestAny = n;
            }
        }
        return requireVulnerable ? bestVuln : (bestVuln ?? bestAny);
    }

    private int FindNearestDroppedItem(float maxDistPixels)
    {
        int bestIdx = -1;
        float bestDist = maxDistPixels;
        for (int i = 0; i < Main.maxItems; i++)
        {
            Item it = Main.item[i];
            if (!it.active || it.stack <= 0)
                continue;
            float d = Vector2.Distance(Player.Center, it.Center);
            if (d < bestDist)
            {
                bestDist = d;
                bestIdx = i;
            }
        }
        return bestIdx;
    }
}
