using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

/// <summary>The import audit's rules, and the rocks pass them.</summary>
public class ImportAuditTests
{
    static ImportAudit.MeshInfo Mesh(string name, Vector3 centre, Vector3 size, int triangles = 1000, bool rendered = true) =>
        new() { name = name, bounds = new Bounds(centre, size), triangles = triangles, rendered = rendered };

    static List<string> Check(params ImportAudit.MeshInfo[] meshes) => ImportAudit.CheckModel(meshes, false);

    [Test]
    public void GoodModelPasses()
    {
        CollectionAssert.IsEmpty(Check(Mesh("Crate", new Vector3(0, 0.5f, 0), Vector3.one)));
    }

    [Test]
    public void ScaleInCentimetresIsReported()
    {
        StringAssert.Contains("Scale", Check(Mesh("Crate", new Vector3(0, 50, 0), Vector3.one * 100000))[0]);
        StringAssert.Contains("Scale", Check(Mesh("Bolt", Vector3.zero, Vector3.one * 0.001f))[0]);
    }

    [Test]
    public void FarPivotIsReported()
    {
        StringAssert.Contains("Pivot", Check(Mesh("Crate", new Vector3(20, 0, 0), Vector3.one))[0]);
    }

    [Test]
    public void LodsMustBeConsecutiveAndLighter()
    {
        CollectionAssert.IsEmpty(Check(Mesh("Rover_LOD0", Vector3.zero, Vector3.one, 9000), Mesh("Rover_LOD1", Vector3.zero, Vector3.one, 3000)));
        CollectionAssert.IsEmpty(Check(Mesh("Rock", Vector3.zero, Vector3.one, 3000), Mesh("Rock_LOD1", Vector3.zero, Vector3.one, 750)));
        StringAssert.Contains("LOD1 is missing", Check(Mesh("Rover_LOD0", Vector3.zero, Vector3.one, 9000), Mesh("Rover_LOD2", Vector3.zero, Vector3.one, 1000))[0]);
        StringAssert.Contains("not fewer", Check(Mesh("Rover_LOD0", Vector3.zero, Vector3.one, 9000), Mesh("Rover_LOD1", Vector3.zero, Vector3.one, 9000))[0]);
        StringAssert.Contains("no LODs", Check(Mesh("Rover", Vector3.zero, Vector3.one, 80000))[0]);
    }

    [Test]
    public void CollidersAreReported()
    {
        StringAssert.Contains("Generate Colliders", ImportAudit.CheckModel(new[] { Mesh("Crate", Vector3.zero, Vector3.one) }, true)[0]);
        StringAssert.Contains("renderer", Check(Mesh("Crate", Vector3.zero, Vector3.one), Mesh("UCX_Crate", Vector3.zero, Vector3.one))[0]);
        CollectionAssert.IsEmpty(Check(Mesh("Crate", Vector3.zero, Vector3.one), Mesh("Crate_COL", Vector3.zero, Vector3.one, rendered: false)));
    }

    [Test]
    public void TextureRolesAndSettings()
    {
        Assert.AreEqual(ImportAudit.TextureRole.Normal, ImportAudit.RoleOf("Assets/Graphics/Rocks/Rock_001_normal.png"));
        Assert.AreEqual(ImportAudit.TextureRole.Normal, ImportAudit.RoleOf("Assets/Graphics/Textures/NormalMaps/Wave A.png"));
        Assert.AreEqual(ImportAudit.TextureRole.Data, ImportAudit.RoleOf("Assets/X/Hull_Roughness.png"));
        Assert.AreEqual(ImportAudit.TextureRole.Colour, ImportAudit.RoleOf("Assets/X/Hull_albedo.png"));
        Assert.AreEqual(ImportAudit.TextureRole.Unknown, ImportAudit.RoleOf("Assets/X/Ocean.png"));

        CollectionAssert.IsEmpty(ImportAudit.CheckTexture(ImportAudit.TextureRole.Normal, TextureImporterType.NormalMap, false));
        Assert.AreEqual(1, ImportAudit.CheckTexture(ImportAudit.TextureRole.Normal, TextureImporterType.Default, true).Count);
        Assert.AreEqual(1, ImportAudit.CheckTexture(ImportAudit.TextureRole.Data, TextureImporterType.Default, true).Count);
        Assert.AreEqual(1, ImportAudit.CheckTexture(ImportAudit.TextureRole.Colour, TextureImporterType.Default, false).Count);
        CollectionAssert.IsEmpty(ImportAudit.CheckTexture(ImportAudit.TextureRole.Unknown, TextureImporterType.Default, true));
    }

    [Test]
    public void RocksPassTheAudit()
    {
        var found = ImportAudit.AuditProject("Assets/Graphics/Rocks");
        foreach ((string path, string problem) in found)
            Debug.Log($"{path}: {problem}");
        CollectionAssert.IsEmpty(found);
    }
}
