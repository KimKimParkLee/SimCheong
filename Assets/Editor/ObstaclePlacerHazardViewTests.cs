using NUnit.Framework;
using UnityEngine;

// #70(B-2): 실제 탐지 원기둥과 라벨이 HazardView에 연결되어 사용자 모드에서 함께 숨겨지는지 검증한다.
public class ObstaclePlacerHazardViewTests
{
    private GameObject prefab;
    private GameObject playerObject;
    private WorldTrack track;

    [SetUp]
    public void SetUp()
    {
        prefab = new GameObject("#70 Prefab");
        playerObject = new GameObject("#70 Player");
        track = new WorldTrack
        {
            id = 900001,
            label = "car",
            position = new Vector3(0f, 0f, 3f),
            state = WorldTrackState.Confirmed
        };
    }

    [TearDown]
    public void TearDown()
    {
        HazardView.Unregister(track.id);
        HazardView.SetVisualsVisible(true);
        if (track.instance != null) Object.DestroyImmediate(track.instance);
        Object.DestroyImmediate(prefab);
        Object.DestroyImmediate(playerObject);
    }

    [Test]
    public void CylinderLabelIsHiddenAndShownWithVisuals()
    {
        Spawn();

        HazardView.SetVisualsVisible(false);
        AssertLabelRenderers(false);

        HazardView.SetVisualsVisible(true);
        AssertLabelRenderers(true);
    }

    [Test]
    public void CylinderSpawnedWhileHiddenStartsHidden()
    {
        HazardView.SetVisualsVisible(false);

        Spawn();

        AssertLabelRenderers(false);
    }

    [Test]
    public void LabelKeepsWorldSizeUnderScaledCylinder()
    {
        Spawn();

        Assert.AreSame(track.instance.transform, track.labelObj.transform.parent);
        Assert.Less(Vector3.Distance(Vector3.one, track.labelObj.transform.lossyScale), 0.001f, "원기둥 크기를 따라 글자가 찌그러지면 안 된다.");
    }

    [Test]
    public void UnregisteredCylinderIsNoLongerControlled()
    {
        Spawn();

        HazardView.Unregister(track.id);
        HazardView.SetVisualsVisible(false);

        AssertLabelRenderers(true);
    }

    private void Spawn()
    {
        ObstaclePlacer.ApplyTrackVisuals(track, track.label, prefab, playerObject.transform);
        Assert.IsNotNull(track.instance);
    }

    private void AssertLabelRenderers(bool enabled)
    {
        Renderer[] renderers = track.labelObj.GetComponentsInChildren<Renderer>(true);
        CollectionAssert.IsNotEmpty(renderers);
        foreach (Renderer r in renderers) Assert.AreEqual(enabled, r.enabled);
    }
}
