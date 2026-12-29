using System;

namespace DW.Sim.Script;

/// <summary>Numbers of the cells shared between engine and script. The same in all 201 PODs. Brains and missions differ from 513 on.</summary>
public static class Cell
{
    public const int TeamId = 0, ShipId = 1, StarDate = 2, ShieldsLevel = 3, HullIntegrity = 4, ShipX = 5, ShipXVel = 8,
        AbsoluteSpeed = 11, FacingSpeed = 12, ShieldActiveStat = 13, BrakeActiveStat = 14, Yaw = 15, LastHitBy = 16, TimeLastHit = 17,
        GameTime = 18, MaxWorkingWeaponRange = 19, BestWeaponRange = 20,
        RecvMessageType = 27, RecvMessageFrom = 28, RecvMessageVal1 = 29, ReturnVal = 32, Param1 = 35,
        InputX = 41, InputZ = 42, OutputX = 43, OutputZ = 44, ParamAngle = 45, ParamDist = 46, CurrentOrder = 48, State = 49,
        AttackRangeInit = 51, GetToSpeed = 52, AttackSpeed = 53, ShipStatus = 54, FireRule = 57, AiAltitude = 58, Tactic = 59,
        AlertStage = 60, GuardObject = 61, ContactOrder = 64, ContactedNum = 145, ContactId = 146, ContactRange = 147, ContactType = 148,
        ContactTargetId = 149, AimAtSystem = 150, PursuitRange = 151, MaxImpulseSpd = 152, TeamSize = 153, TeamIds = 161, TeamSides = 417,
        CaptainTraits = 481, CurrentVisualRange = 491, CurrentSensorRange = 492, NumPlayerControl = 493, TargetId = 494, TargetX = 495,
        AmCloaked = 498, AmDockingWithShipId = 500, SharedCount = 511;
}

/// <summary>The cells through which autopilot, orders and weapons talk to a ship brain. Everything else is copied in by <see cref="ScriptRuntime"/>.</summary>
public readonly struct ScriptCells(float[] cells)
{
    /// <summary>1 idle, 10 attack approach, 11 moving, 12 attacking. Written by scripts, orders and autopilot (0x413450).</summary>
    public int State { get => (int)cells[Cell.State]; set => cells[Cell.State] = value; }
    /// <summary>-1 none. Validated at every intrinsic: gone or not targetable any more = lost.</summary>
    public int TargetId { get => (int)cells[Cell.TargetId]; set => cells[Cell.TargetId] = value; }
    public int CurrentOrder { get => (int)cells[Cell.CurrentOrder]; set => cells[Cell.CurrentOrder] = value; }
    /// <summary>Way point: input of MOVE_TO_COORD, rewritten by the path planning.</summary>
    public float TargetX { get => cells[Cell.TargetX]; set => cells[Cell.TargetX] = value; }
    public float TargetY { get => cells[Cell.TargetX + 1]; set => cells[Cell.TargetX + 1] = value; }
    public float TargetZ { get => cells[Cell.TargetX + 2]; set => cells[Cell.TargetX + 2] = value; }
    public float AiAltitude { get => cells[Cell.AiAltitude]; set => cells[Cell.AiAltitude] = value; }
    /// <summary>TACTIC_*: 0 ranged, 1 joust, 2 port, 3 starboard, 4 circle, 5 aft, 6 hit and run, 7 flank, 8 fore, 9 commandeer, 10 bomb.</summary>
    public int Tactic { get => (int)cells[Cell.Tactic]; set => cells[Cell.Tactic] = value; }
    /// <summary>The autopilot raises it to BestWeaponRange on computer ships.</summary>
    public float AttackRangeInit { get => cells[Cell.AttackRangeInit]; set => cells[Cell.AttackRangeInit] = value; }
    /// <summary>Units per tick, or 6900 full impulse, 6901 warp.</summary>
    public float GetToSpeed { get => cells[Cell.GetToSpeed]; set => cells[Cell.GetToSpeed] = value; }
    public float AttackSpeed { get => cells[Cell.AttackSpeed]; set => cells[Cell.AttackSpeed] = value; }
    /// <summary>STATUS_*: -4 dead, -3 disabled, -2 withdrawn, -1 critical, 0 nominal, 1 dormant, 2 hidden. What GET_STATUS shows to others.</summary>
    public int ShipStatus { get => (int)cells[Cell.ShipStatus]; set => cells[Cell.ShipStatus] = value; }
    public int FireRule { get => (int)cells[Cell.FireRule]; set => cells[Cell.FireRule] = value; }
    public int AlertStage { get => (int)cells[Cell.AlertStage]; set => cells[Cell.AlertStage] = value; }
    public int GuardObject { get => (int)cells[Cell.GuardObject]; set => cells[Cell.GuardObject] = value; }
    /// <summary>AIM_AT_*: 0 ship, 1 shields, 2 weapons, 3 engines.</summary>
    public int AimAtSystem { get => (int)cells[Cell.AimAtSystem]; set => cells[Cell.AimAtSystem] = value; }
    public float PursuitRange { get => cells[Cell.PursuitRange]; set => cells[Cell.PursuitRange] = value; }

    public Span<float> All => cells;
}
