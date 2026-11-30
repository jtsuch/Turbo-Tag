using System;
using UnityEngine;

/// <summary>
/// A map's bot navigation, made in the editor by BotNavBuilder (job BuildBotNav) into Resources/BotNav/{Map}:
/// the walkable mesh (a NavMeshData asset of the same name, baked for a lying-down penguin so every crawl space is in
/// it), the moves that join its pieces (jumps, drops, climbs, ledge grabs, zip lines, pads), and the scored hiding
/// spots. Runtime: <see cref="BotNav"/>.
/// </summary>
public class BotNavData : ScriptableObject
{
    public enum LinkKind
    {
        Drop = 0,        // Walk off a ledge to the floor below
        Jump = 1,        // A walking jump across a gap or up a step (≤ 3 m up)
        SprintJump = 2,  // A running jump across a wide gap
        Climb = 3,       // Climb a wall face to its top (jump, hold forward; a ledge grab finishes it)
        LedgeGrab = 4,   // Jump and grab an edge overhead (a hatch, a ledge without a climbable face)
        Zip = 5,         // Ride a zip line (Grab under the cable)
        Pad = 6,         // Walk onto a bounce, boost or teleport pad
    }

    [Serializable]
    public struct Link
    {
        public Vector3 start, end;
        public LinkKind kind;
        public float cost;   // Extra path cost (seconds-ish): risky moves cost more, so walking wins when it's close
    }

    public enum Stance { Stand = 0, Crouch = 1, Prone = 2 }

    [Serializable]
    public struct Spot
    {
        public Vector3 position;
        public Stance stance;     // What fits there (lower = harder to see)
        public float hidden;      // 0..1: how little of the map sees it
        public float enclosed;    // 0..1: walls round it
        public int exits;         // Open directions (a runner wants more than one)
    }

    public Link[] links = new Link[0];
    public Spot[] spots = new Spot[0];
    public Vector3[] waypoints = new Vector3[0];   // Spread-out walkable points (patrols, wandering, searching)
    public string builtFrom;                        // The scene and when (for the report)
}
