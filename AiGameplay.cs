#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Terraria;
using Terraria.GameInput;
using Terraria.ID;

namespace TerraMcpBridge;

public static class AiGameplay
{
    public static ApiResult HandleAct(JsonElement? body)
    {
        if (Main.netMode == NetmodeID.MultiplayerClient)
            return new ApiResult(409, new { error = "Live AI actions are only supported in Singleplayer (or host)." });
        if (Main.dedServ || Main.LocalPlayer == null || !Main.LocalPlayer.active)
            return new ApiResult(409, new { error = "No active local player in this session." });

        Player p = Main.LocalPlayer;
        AiControlState st = AiControllerPlayer.State;

        if (GetOptionalBool(body, "stop") == true)
        {
            st.Reset();
            return new ApiResult(200, new { ok = true, stopped = true });
        }

        st.ClearSequence();
        int durationMs = GetOptionalInt(body, "durationMs") ?? 2500;
        st.Active = true;
        st.NavMode = "none"; // explicit act overrides autopilot nav
        st.ExpiresAtMs = durationMs > 0 ? Environment.TickCount64 + Math.Clamp(durationMs, 50, 60000) : 0;

        var triggeredSkills = body.HasValue && body.Value.ValueKind == JsonValueKind.Object
            ? ApplyStepFields(p, st, body.Value)
            : new List<string>();

        return new ApiResult(200, new
        {
            ok = true,
            selectedSlot = p.selectedItem,
            triggeredSkills,
            autopilot = st.DescribeStatus(),
        });
    }

    public static ApiResult HandleSequence(JsonElement? body)
    {
        if (Main.netMode == NetmodeID.MultiplayerClient)
            return new ApiResult(409, new { error = "Live AI sequences are only supported in Singleplayer (or host)." });
        if (Main.dedServ || Main.LocalPlayer == null || !Main.LocalPlayer.active)
            return new ApiResult(409, new { error = "No active local player in this session." });

        Player p = Main.LocalPlayer;
        AiControlState st = AiControllerPlayer.State;

        if (GetOptionalBool(body, "stop") == true)
        {
            st.Reset();
            return new ApiResult(200, new { ok = true, stopped = true });
        }

        if (!body.HasValue || body.Value.ValueKind != JsonValueKind.Object ||
            !body.Value.TryGetProperty("steps", out var stepsElem) || stepsElem.ValueKind != JsonValueKind.Array)
        {
            return new ApiResult(400, new { error = "Missing required 'steps' array (each step takes 'atMs' + action fields)." });
        }

        var steps = new List<SequenceStep>();
        int maxAtMs = 0;
        foreach (var item in stepsElem.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            int atMs = Math.Max(0, GetOptionalInt(item, "atMs") ?? 0);
            if (atMs > maxAtMs) maxAtMs = atMs;
            steps.Add(new SequenceStep { AtMs = atMs, Payload = item.Clone() });
            if (steps.Count >= 128) break;
        }

        if (steps.Count == 0)
            return new ApiResult(400, new { error = "'steps' array must contain at least one step object." });

        steps.Sort((a, b) => a.AtMs.CompareTo(b.AtMs));

        bool loop = GetOptionalBool(body, "loop") ?? false;
        int loopCount = GetOptionalInt(body, "loopCount") ?? (loop ? -1 : 0);
        int totalDurationMs = GetOptionalInt(body, "totalDurationMs") ?? (maxAtMs + 100);
        totalDurationMs = Math.Clamp(totalDurationMs, maxAtMs, 120000);

        st.ClearSequence();
        st.NavMode = "none";
        st.Active = true;
        st.ExpiresAtMs = 0; // Sequence drives its own completion/stop

        // Apply optional sequence-wide reflex settings
        if (GetOptionalBool(body, "autoDodge") is bool dodge) st.AutoDodge = dodge;
        if (GetOptionalBool(body, "autoHeal") is bool heal) st.AutoHeal = heal;
        if (GetOptionalFloat(body, "healThreshold") is float ht) st.HealThreshold = Math.Clamp(ht, 0.1f, 0.95f);

        st.SequenceSteps.AddRange(steps);
        st.SequenceIndex = 0;
        st.SequenceStartMs = Environment.TickCount64;
        st.SequenceLengthMs = totalDurationMs;
        st.SequenceLoop = loop;
        st.SequenceLoopsRemaining = loopCount;
        st.SequenceStatus = "running";

        // Fire atMs == 0 steps immediately on this tick
        var immediateSkills = new List<string>();
        while (st.SequenceIndex < st.SequenceSteps.Count && st.SequenceSteps[st.SequenceIndex].AtMs <= 0)
        {
            immediateSkills.AddRange(ApplyStepFields(p, st, st.SequenceSteps[st.SequenceIndex++].Payload));
        }

        return new ApiResult(200, new
        {
            ok = true,
            stepCount = steps.Count,
            totalDurationMs,
            loop,
            loopCount,
            immediateSkills,
            autopilot = st.DescribeStatus(),
        });
    }

    internal static List<string> ApplyStepFields(Player p, AiControlState st, JsonElement obj)
    {
        var triggeredSkills = new List<string>();

        // Optional conditional guard: ifHpBelow (0..1)
        if (obj.TryGetProperty("ifHpBelow", out var hpProp) && hpProp.TryGetSingle(out float maxHpRatio))
        {
            float ratio = p.statLifeMax2 > 0 ? (float)p.statLife / p.statLifeMax2 : 1f;
            if (ratio >= maxHpRatio)
                return triggeredSkills;
        }

        if (GetOptionalBool(obj, "stop") == true)
        {
            st.Move = "stop";
            st.Jump = false;
            st.Fly = false;
            st.DropDown = false;
            st.Attack = false;
            st.AltAttack = false;
            return triggeredSkills;
        }

        // Optional slot/item selection before acting
        int? selectSlot = GetOptionalInt(obj, "selectSlot");
        string? selectItem = GetOptionalString(obj, "selectItem");
        if (selectSlot.HasValue && selectSlot.Value >= 0 && selectSlot.Value <= 9)
            p.selectedItem = selectSlot.Value;
        else if (!string.IsNullOrWhiteSpace(selectItem))
            TrySelectItemQuick(p, selectItem);

        string? move = GetOptionalString(obj, "move");
        if (!string.IsNullOrWhiteSpace(move))
            st.Move = move.Trim().ToLowerInvariant();
        if (obj.TryGetProperty("preferredRange", out var prProp) && prProp.TryGetSingle(out float pr))
            st.PreferredRangeTiles = Math.Clamp(pr, 3f, 80f);

        if (GetOptionalBool(obj, "jump") is bool jump) st.Jump = jump;
        if (GetOptionalBool(obj, "fly") is bool fly) st.Fly = fly;
        if (GetOptionalBool(obj, "dropDown") is bool dd) st.DropDown = dd;
        if (GetOptionalBool(obj, "attack") is bool atk) st.Attack = atk;
        if (GetOptionalBool(obj, "altAttack") is bool aatk) st.AltAttack = aatk;
        if (GetOptionalBool(obj, "autoDodge") is bool dodge) st.AutoDodge = dodge;
        if (GetOptionalBool(obj, "autoHeal") is bool heal) st.AutoHeal = heal;
        if (obj.TryGetProperty("healThreshold", out var htProp) && htProp.TryGetSingle(out float ht))
            st.HealThreshold = Math.Clamp(ht, 0.1f, 0.95f);

        // Aim target
        if (obj.TryGetProperty("aim", out var aimElem) && aimElem.ValueKind == JsonValueKind.Object)
        {
            string mode = (GetOptionalString(aimElem, "mode") ?? "none").Trim().ToLowerInvariant();
            st.Aim = new AimSpec
            {
                Mode = mode,
                NpcIndex = GetOptionalInt(aimElem, "npcIndex"),
                TileX = GetOptionalInt(aimElem, "x"),
                TileY = GetOptionalInt(aimElem, "y"),
                LeadVelocity = GetOptionalBool(aimElem, "leadVelocity") ?? true,
            };
        }

        // Dash pulse
        string? dash = GetOptionalString(obj, "dash")?.Trim().ToLowerInvariant();
        if (dash == "left") AiControllerPlayer.QueueDash(-1);
        else if (dash == "right") AiControllerPlayer.QueueDash(1);

        // Tile interaction
        if (obj.TryGetProperty("interact", out var interElem) && interElem.ValueKind == JsonValueKind.Object)
        {
            int? ix = GetOptionalInt(interElem, "x");
            int? iy = GetOptionalInt(interElem, "y");
            if (ix.HasValue && iy.HasValue)
            {
                st.InteractTileX = ix.Value;
                st.InteractTileY = iy.Value;
                st.UseTileOnce = true;
            }
        }

        // Mine target tile
        if (obj.TryGetProperty("mine", out var mineElem) && mineElem.ValueKind == JsonValueKind.Object)
        {
            int? mx = GetOptionalInt(mineElem, "x");
            int? my = GetOptionalInt(mineElem, "y");
            bool autoPick = GetOptionalBool(mineElem, "autoSelectPickaxe") ?? true;
            if (mx.HasValue && my.HasValue)
            {
                if (autoPick) SelectBestPickaxe(p);
                st.Aim = new AimSpec { Mode = "tile", TileX = mx.Value, TileY = my.Value, LeadVelocity = false };
                st.Attack = true;
            }
        }

        // Skills & modded keybinds
        string? singleSkill = GetOptionalString(obj, "skill");
        if (!string.IsNullOrWhiteSpace(singleSkill))
            triggeredSkills.Add(TriggerSkill(p, singleSkill));

        if (obj.TryGetProperty("skills", out var skillsElem) && skillsElem.ValueKind == JsonValueKind.Array)
        {
            foreach (var elem in skillsElem.EnumerateArray())
            {
                if (elem.ValueKind == JsonValueKind.String)
                {
                    string? s = elem.GetString();
                    if (!string.IsNullOrWhiteSpace(s))
                        triggeredSkills.Add(TriggerSkill(p, s));
                }
            }
        }

        return triggeredSkills;
    }

    public static ApiResult HandleNavigate(JsonElement? body)
    {
        if (Main.netMode == NetmodeID.MultiplayerClient)
            return new ApiResult(409, new { error = "Live AI navigation is only supported in Singleplayer (or host)." });
        if (Main.dedServ || Main.LocalPlayer == null || !Main.LocalPlayer.active)
            return new ApiResult(409, new { error = "No active local player in this session." });

        AiControlState st = AiControllerPlayer.State;
        string mode = (GetOptionalString(body, "mode") ?? "stop").Trim().ToLowerInvariant();
        if (mode == "stop")
        {
            st.Reset();
            return new ApiResult(200, new { ok = true, stopped = true });
        }

        st.ClearSequence();
        int durationMs = GetOptionalInt(body, "durationMs") ?? 8000;
        st.Active = true;
        st.ExpiresAtMs = durationMs > 0 ? Environment.TickCount64 + Math.Clamp(durationMs, 100, 120000) : 0;
        st.NavMode = mode;
        st.LastNavResult = "running";
        st.NavArrivalRadius = Math.Clamp(GetOptionalFloat(body, "arrivalRadius") ?? (mode == "to_npc" ? 6f : 2.5f), 1f, 30f);

        switch (mode)
        {
            case "to_tile":
                int? tx = GetOptionalInt(body, "x");
                int? ty = GetOptionalInt(body, "y");
                if (!tx.HasValue || !ty.HasValue)
                    return new ApiResult(400, new { error = "mode 'to_tile' requires 'x' and 'y'." });
                st.NavTargetX = tx.Value;
                st.NavTargetY = ty.Value;
                break;

            case "to_npc":
                int? npcIdx = GetOptionalInt(body, "npcIndex");
                if (!npcIdx.HasValue)
                    return new ApiResult(400, new { error = "mode 'to_npc' requires 'npcIndex'." });
                st.NavNpcIndex = npcIdx.Value;
                break;

            case "to_item":
                st.NavItemIndex = GetOptionalInt(body, "itemIndex");
                break;

            case "kite_boss":
                st.NavNpcIndex = GetOptionalInt(body, "npcIndex");
                st.PreferredRangeTiles = Math.Clamp(GetOptionalFloat(body, "preferredRange") ?? 18f, 4f, 60f);
                st.AutoDodge = GetOptionalBool(body, "autoDodge") ?? true;
                st.NavAutoAttack = GetOptionalBool(body, "autoAttack") ?? true;
                st.AutoHeal = GetOptionalBool(body, "autoHeal") ?? true;
                st.HealThreshold = Math.Clamp(GetOptionalFloat(body, "healThreshold") ?? 0.55f, 0.1f, 0.95f);
                st.Aim = new AimSpec
                {
                    Mode = st.NavNpcIndex.HasValue ? "npc" : "nearest_boss",
                    NpcIndex = st.NavNpcIndex,
                    LeadVelocity = true,
                };
                break;

            case "explore":
                string dir = (GetOptionalString(body, "direction") ?? "right").Trim().ToLowerInvariant();
                st.NavExploreDir = dir == "left" ? -1 : 1;
                break;

            default:
                st.NavMode = "none";
                return new ApiResult(400, new { error = $"Unknown navigate mode '{mode}'. Use to_tile, to_npc, to_item, kite_boss, explore, or stop." });
        }

        return new ApiResult(200, new
        {
            ok = true,
            autopilot = st.DescribeStatus(),
        });
    }

    private static string TriggerSkill(Player p, string raw)
    {
        string s = raw.Trim();
        string lower = s.ToLowerInvariant();
        switch (lower)
        {
            case "quick_heal": p.QuickHeal(); return "quick_heal";
            case "quick_mana": p.QuickMana(); return "quick_mana";
            case "quick_buff": p.QuickBuff(); return "quick_buff";
            case "quick_mount": p.QuickMount(); return "quick_mount";
            case "quick_grapple": AiControllerPlayer.QueueGrappleOnce(); return "quick_grapple";
            case "dash_left": AiControllerPlayer.QueueDash(-1); return "dash_left";
            case "dash_right": AiControllerPlayer.QueueDash(1); return "dash_right";
            case "set_bonus": AiControllerPlayer.QueueDash(0); return "set_bonus";
            case "quick_stack": p.QuickStackAllChests(); return "quick_stack";
        }

        // Modded or vanilla keybind lookup
        string query = lower.StartsWith("keybind:") ? s[8..].Trim() : s;
        var keys = PlayerInput.Triggers.Current.KeyStatus.Keys;
        string? match = keys.FirstOrDefault(k => k.Equals(query, StringComparison.OrdinalIgnoreCase))
                        ?? keys.FirstOrDefault(k => k.Contains(query, StringComparison.OrdinalIgnoreCase));
        if (match != null)
        {
            AiControllerPlayer.QueueKeybind(match);
            return $"keybind:{match}";
        }

        return $"unknown:{s}";
    }

    private static void TrySelectItemQuick(Player p, string itemSpec)
    {
        if (!PlayerAndWorldActions.TryResolveItem(itemSpec, out int itemType, out _, out _))
            return;
        for (int i = 0; i < 10; i++)
        {
            if (!p.inventory[i].IsAir && p.inventory[i].type == itemType)
            {
                p.selectedItem = i;
                return;
            }
        }
        for (int i = 10; i < 50; i++)
        {
            if (!p.inventory[i].IsAir && p.inventory[i].type == itemType)
            {
                (p.inventory[i], p.inventory[0]) = (p.inventory[0], p.inventory[i]);
                p.selectedItem = 0;
                return;
            }
        }
    }

    private static void SelectBestPickaxe(Player p)
    {
        int bestSlot = -1;
        int bestPick = 0;
        for (int i = 0; i < 50; i++)
        {
            Item it = p.inventory[i];
            if (!it.IsAir && it.pick > bestPick)
            {
                bestPick = it.pick;
                bestSlot = i;
            }
        }
        if (bestSlot < 0) return;
        if (bestSlot < 10)
        {
            p.selectedItem = bestSlot;
        }
        else
        {
            (p.inventory[bestSlot], p.inventory[9]) = (p.inventory[9], p.inventory[bestSlot]);
            p.selectedItem = 9;
        }
    }

    private static int? GetOptionalInt(JsonElement? body, string name) =>
        body.HasValue && body.Value.ValueKind == JsonValueKind.Object ? GetOptionalInt(body.Value, name) : null;

    private static int? GetOptionalInt(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.TryGetInt32(out int v) ? v : null;

    private static float? GetOptionalFloat(JsonElement? body, string name)
    {
        if (!body.HasValue || body.Value.ValueKind != JsonValueKind.Object) return null;
        return body.Value.TryGetProperty(name, out var prop) && prop.TryGetSingle(out float v) ? v : null;
    }

    private static bool? GetOptionalBool(JsonElement? body, string name) =>
        body.HasValue && body.Value.ValueKind == JsonValueKind.Object ? GetOptionalBool(body.Value, name) : null;

    private static bool? GetOptionalBool(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && (prop.ValueKind == JsonValueKind.True || prop.ValueKind == JsonValueKind.False)
            ? prop.GetBoolean()
            : null;

    private static string? GetOptionalString(JsonElement? body, string name) =>
        body.HasValue && body.Value.ValueKind == JsonValueKind.Object ? GetOptionalString(body.Value, name) : null;

    private static string? GetOptionalString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String ? prop.GetString() : null;
}
