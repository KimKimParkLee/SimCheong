using System.Collections.Generic;

[System.Serializable]
public class ReplayFrame
{
    public int frameIndex;
    public float time;
    public float[] pos;
    public float[] rot;
    public int photoWidth;
    public int photoHeight;
    public List<TestDetection> detections;
}

[System.Serializable]
public class ReplayData
{
    public List<ReplayFrame> frames;
}