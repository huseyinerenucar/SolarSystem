using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

/// <summary>
/// Physics runs in Script mode from <see cref="SimulationLoop"/>, which does not call
/// FixedUpdate. Code that must run once per physics step subscribes to
/// <see cref="SimulationLoop.BeforePhysicsStep"/> or <see cref="SimulationLoop.AfterPhysicsStep"/>.
/// Only the components below keep a FixedUpdate, as the fallback for scenes without a loop;
/// each of them returns at once while <see cref="SimulationLoop.Driving"/>.
/// </summary>
public class PhysicsStepRuleTests
{
    static readonly HashSet<string> Fallbacks = new()
    {
        nameof(NBodySimulation),
        nameof(GravityBody),
        nameof(FloatingOriginController),
        "DebugMovementScript",
    };

    [Test]
    public void OnlyFallbacksUseFixedUpdate()
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        List<string> offenders = typeof(SimulationLoop).Assembly.GetTypes()
            .Where(t => typeof(MonoBehaviour).IsAssignableFrom(t))
            .Where(t => t.GetMethod("FixedUpdate", flags, null, System.Type.EmptyTypes, null) != null)
            .Select(t => t.Name)
            .Where(name => !Fallbacks.Contains(name))
            .ToList();
        Assert.IsEmpty(offenders,
            "FixedUpdate does not run under SimulationLoop; subscribe to SimulationLoop.BeforePhysicsStep/AfterPhysicsStep instead");
    }
}
