using System.Collections.Generic;
using System.Diagnostics;
using UnityEditor.Profiling;
using UnityEngine;

public class Graphics_Pipeline : MonoBehaviour
{
    // ________Inspector________

    [Header("Scene References")]
    public Texture2D textureFile;   
    public GameObject ScreenGO;

    [Header("Settings")]
    public int textureSize = 1024;
    public Color backgroundColor = new Color(0.15f, 0.15f, 0.2f, 1f);
    public bool drawWireframe = false;

    [Header("RuntimeVars")]
    public float DeltaTime;
    public int frameRate;

    // ________Fields________
    private Model myModel;
    private Texture2D screenTexture;
    private Color32[] clear32;
    private Color32[] frameBuffer;
    private Color32[] source32;
    private float[] zBuffer;
   
    private int sourceWidth;
    private int sourceHeight;
    private float angle = 0f;
    private static readonly Color32 lineColour = new Color32(255, 0, 0, 255);

    [Header("Model Settings")]
    public float rotationrate = 1f;

    // Demo camera / transform values (used by RunPipelineDemo)
    [Header("Camera Settings")]
    private float rotationAngle = 30f;
    private Vector3 rotationAxis = new Vector3(0.935674292f, 0.249513145f, 0.249513145f);
    private Vector3 scaleBy = new Vector3(3, 1, 4);
    private Vector3 translateBy = new Vector3(-5, 4, 5);
    private Vector3 cameraPosition = new Vector3(17, 7, 54);
    private Vector3 cameraTarget = new Vector3(4, 3, 4);
    private Vector3 cameraUp = new Vector3(0.30656967f, 0.245255736f, 0.919709009f);
    public float fieldOfView = 60f;
    private float aspectRatio = 16f / 9f;
    public float nearPlane = 0.3f;
    public float farPlane = 1000f;


    // ________Setup________

    void Start()
    {
        if (textureFile == null) { UnityEngine.Debug.LogError("textureFile is not assigned in the Inspector!"); enabled = false; return; }
        if (ScreenGO == null) { UnityEngine.Debug.LogError("ScreenGO is not assigned in the Inspector!"); enabled = false; return; }

        myModel = new Model(textureSize);
        InitBuffers();
        RunPipelineDemo();
    }

    private void InitBuffers()
    {
        int count = textureSize * textureSize;

        screenTexture = new Texture2D(textureSize, textureSize, TextureFormat.RGBA32, false);
        screenTexture.filterMode = FilterMode.Point;

        Color32 bg = backgroundColor;
        clear32 = new Color32[count];
        for (int i = 0; i < count; i++) clear32[i] = bg;
        frameBuffer = new Color32[count];
        zBuffer = new float[count];

        source32 = textureFile.GetPixels32();
        sourceWidth = textureFile.width;
        sourceHeight = textureFile.height;

        ScreenGO.GetComponent<Renderer>().material.mainTexture = screenTexture;
    }


    // ________Per-frame rendering________

    void Update()
    {
        long FrameTimeStart = Stopwatch.GetTimestamp();

        angle += rotationrate * DeltaTime;


        // Build the transformation matrices and apply them to the model's vertices
        Matrix4x4 world = Matrix4x4.TRS(new Vector3(0, 0, 10), Quaternion.AngleAxis(angle, Vector3.up), Vector3.one);
        Matrix4x4 view = Matrix4x4.LookAt(Vector3.zero, new Vector3(0, 0, 10), Vector3.up).inverse;
        Matrix4x4 proj = Matrix4x4.Perspective(fieldOfView, 1f, nearPlane, farPlane);
        Matrix4x4 super = proj * view * world;

        
        List<Vector4> transformed = MatrixTransform(super, Homog(myModel.vertices));
        List<Vector2> projected = new List<Vector2>(transformed.Count);
        foreach (Vector4 v in transformed)
            projected.Add(new Vector2(v.x / v.w, v.y / v.w));

        // frame buffer = background colour, Z buffer = maximum distance of the frustum
        System.Array.Copy(clear32, frameBuffer, clear32.Length);
        System.Array.Fill(zBuffer, farPlane);

        for (int i = 0; i < myModel.faces.Count; i++)
        {
            Vector3Int face = myModel.faces[i];
            float wa = transformed[face.x].w, wb = transformed[face.y].w, wc = transformed[face.z].w;

            if (!(wa < 0 && wb < 0 && wc < 0)) continue;   // behind the camera

            Vector3Int tex = myModel.texture_index_list[i];
            DrawTexturedTriangle(
                Pixelize(projected[face.x]), Pixelize(projected[face.y]), Pixelize(projected[face.z]),
                myModel.texture_coordinates[tex.x], myModel.texture_coordinates[tex.y], myModel.texture_coordinates[tex.z],
                -wa, -wb, -wc);   // distance from the camera
        }

        if (drawWireframe)
        {
            foreach (Vector3Int f in myModel.faces)
            {
                bool a = transformed[f.x].w < 0, b = transformed[f.y].w < 0, c = transformed[f.z].w < 0;
                if (a && b) DrawClippedLine(projected[f.x], projected[f.y]);
                if (b && c) DrawClippedLine(projected[f.y], projected[f.z]);
                if (c && a) DrawClippedLine(projected[f.z], projected[f.x]);
            }
        }

        screenTexture.SetPixels32(frameBuffer);
        screenTexture.Apply(false);

        DeltaTime = (Stopwatch.GetTimestamp() - FrameTimeStart) / (float)Stopwatch.Frequency;
        frameRate = (int)(1f / DeltaTime);
    }


    // ________Rasterisation________

    // Viewport (-1..1) to pixel coordinates, origin bottom-left
    private Vector2Int Pixelize(Vector2 v)
    {
        int max = textureSize - 1;
        return new Vector2Int(Mathf.RoundToInt((v.x + 1) / 2f * max),
                              Mathf.RoundToInt((v.y + 1) / 2f * max));
    }

    private void DrawTexturedTriangle(Vector2Int a2, Vector2Int b2, Vector2Int c2,
                                      Vector2 a_t, Vector2 b_t, Vector2 c_t,
                                      float zA, float zB, float zC)
    {
        float ax = b2.x - a2.x, ay = b2.y - a2.y;
        float bx = c2.x - a2.x, by = c2.y - a2.y;
        float denom = ax * by - ay * bx;
        if (Mathf.Approximately(denom, 0f)) return;
        float invDenom = 1f / denom;

        Vector2 A_t = b_t - a_t, B_t = c_t - a_t;

        // 1/distance is linear in screen space, so interpolate that and invert per pixel
        float iA = 1f / zA, iB = 1f / zB, iC = 1f / zC;
        float dB = iB - iA, dC = iC - iA;

        int minX = Mathf.Max(0, Mathf.Min(a2.x, Mathf.Min(b2.x, c2.x)));
        int maxX = Mathf.Min(textureSize - 1, Mathf.Max(a2.x, Mathf.Max(b2.x, c2.x)));
        int minY = Mathf.Max(0, Mathf.Min(a2.y, Mathf.Min(b2.y, c2.y)));
        int maxY = Mathf.Min(textureSize - 1, Mathf.Max(a2.y, Mathf.Max(b2.y, c2.y)));

        float drdx = by * invDenom;
        float dsdx = -ay * invDenom;

        for (int y_p = minY; y_p <= maxY; y_p++)
        {
            float y = y_p - a2.y;
            float x0 = minX - a2.x;
            float r = (x0 * by - y * bx) * invDenom;
            float s = (ax * y - x0 * ay) * invDenom;
            int row = y_p * textureSize;

            for (int x_p = minX; x_p <= maxX; x_p++, r += drdx, s += dsdx)
            {
                if (r < 0f || s < 0f || r + s > 1f) continue;

                float depth = 1f / (iA + r * dB + s * dC);
                int idx = row + x_p;
                if (depth >= zBuffer[idx]) continue;   // something nearer is already there
                zBuffer[idx] = depth;

                float u = a_t.x + r * A_t.x + s * B_t.x;
                float v = a_t.y + r * A_t.y + s * B_t.y;
                int texX = Mathf.Clamp(Mathf.FloorToInt(u * sourceWidth), 0, sourceWidth - 1);
                int texY = Mathf.Clamp(Mathf.FloorToInt(v * sourceHeight), 0, sourceHeight - 1);
                frameBuffer[idx] = source32[texY * sourceWidth + texX];
            }
        }
    }

    private void DrawClippedLine(Vector2 start, Vector2 end)
    {
        if (!LineClip(ref start, ref end)) return;

        foreach (Vector2Int p in Bresenham(Pixelize(start), Pixelize(end)))
        {
            if (p.x >= 0 && p.x < textureSize && p.y >= 0 && p.y < textureSize)
                frameBuffer[p.y * textureSize + p.x] = lineColour;
        }
    }

    // Bresenham for any direction
    public List<Vector2Int> Bresenham(Vector2Int start, Vector2Int end)
    {
        int dx = end.x - start.x;
        int dy = end.y - start.y;

        if (dx < 0)
        {
            List<Vector2Int> reversed = Bresenham(end, start);
            reversed.Reverse();
            return reversed;
        }

        if (dy < 0)
            return NegateY(Bresenham(NegateY(start), NegateY(end)));

        if (dy > dx)
            return SwapXY(Bresenham(SwapXY(start), SwapXY(end)));

        List<Vector2Int> result = new List<Vector2Int>();
        int twoDy = 2 * dy;
        int twoDyMinusDx = 2 * (dy - dx);
        int p = 2 * dy - dx;
        int y = start.y;

        for (int x = start.x; x <= end.x; x++)
        {
            result.Add(new Vector2Int(x, y));

            if (p < 0) p += twoDy;
            else { y++; p += twoDyMinusDx; }
        }

        return result;
    }

    private Vector2Int NegateY(Vector2Int v) { return new Vector2Int(v.x, -v.y); }
    private Vector2Int SwapXY(Vector2Int v) { return new Vector2Int(v.y, v.x); }

    private List<Vector2Int> NegateY(List<Vector2Int> points)
    {
        List<Vector2Int> hold = new List<Vector2Int>(points.Count);
        foreach (Vector2Int v in points) hold.Add(NegateY(v));
        return hold;
    }

    private List<Vector2Int> SwapXY(List<Vector2Int> points)
    {
        List<Vector2Int> hold = new List<Vector2Int>(points.Count);
        foreach (Vector2Int v in points) hold.Add(SwapXY(v));
        return hold;
    }


    // ________Matrix helpers________

    private List<Vector4> Homog(List<Vector3> vertices)
    {
        List<Vector4> result = new List<Vector4>(vertices.Count);
        foreach (Vector3 v in vertices)
            result.Add(new Vector4(v.x, v.y, v.z, 1f));
        return result;
    }

    private List<Vector4> MatrixTransform(Matrix4x4 matrix, List<Vector4> verts)
    {
        List<Vector4> hold = new List<Vector4>(verts.Count);
        foreach (Vector4 v in verts)
            hold.Add(matrix * v);
        return hold;
    }

    private List<Vector2> PerspectiveDivide(List<Vector4> verts)
    {
        // Unity's projection matrix puts -z into w, so dividing by w does x / -z and y / -z
        List<Vector2> hold = new List<Vector2>(verts.Count);
        foreach (Vector4 v in verts)
            hold.Add(new Vector2(v.x / v.w, v.y / v.w));
        return hold;
    }


    // ________Line clipping (Cohen-Sutherland)________

    public bool LineClip(ref Vector2 start, ref Vector2 end)
    {
        OutCode startO = new OutCode(start);
        OutCode endO = new OutCode(end);
        OutCode inViewport = new OutCode();

        // both points inside
        if ((startO + endO) == inViewport)
            return true;

        // both points outside the same edge
        if ((startO * endO) != inViewport)
            return false;

        // make sure start is the point outside the viewport
        if (startO == inViewport)
            return LineClip(ref end, ref start);

        // move start onto the edge
        if (startO.up)
        {
            float n = (end.x - start.x) / (end.y - start.y); // 1/m
            start = new Vector2(start.x + n * (1 - start.y), 1);
            return LineClip(ref start, ref end);
        }

        if (startO.down)
        {
            float n = (end.x - start.x) / (end.y - start.y); // 1/m
            start = new Vector2(start.x + n * (-1 - start.y), -1);
            return LineClip(ref start, ref end);
        }

        if (startO.left)
        {
            float m = (end.y - start.y) / (end.x - start.x);
            start = new Vector2(-1, start.y + m * (-1 - start.x));
            return LineClip(ref start, ref end);
        }

        if (startO.right)
        {
            float m = (end.y - start.y) / (end.x - start.x);
            start = new Vector2(1, start.y + m * (1 - start.x));
            return LineClip(ref start, ref end);
        }

        return false;
    }


    // ________Demo and debug output________

    private void RunPipelineDemo()
    {
        List<Vector4> verts = Homog(myModel.vertices);
        Display("Vertices", verts);

        Matrix4x4 rotationMatrix = Matrix4x4.TRS(Vector3.zero, Quaternion.AngleAxis(rotationAngle, rotationAxis.normalized), Vector3.one);
        Display("Rotation Matrix", rotationMatrix);
        List<Vector4> imageAfterRotation = MatrixTransform(rotationMatrix, verts);
        Display("Image After Rotation", imageAfterRotation);

        Matrix4x4 scaleMatrix = Matrix4x4.TRS(Vector3.zero, Quaternion.identity, scaleBy);
        Display("Scale Matrix", scaleMatrix);
        List<Vector4> imageAfterScale = MatrixTransform(scaleMatrix, imageAfterRotation);
        Display("Image After Scale", imageAfterScale);

        Matrix4x4 translationMatrix = Matrix4x4.TRS(translateBy, Quaternion.identity, Vector3.one);
        Display("Translation Matrix", translationMatrix);
        List<Vector4> imageAfterTranslation = MatrixTransform(translationMatrix, imageAfterScale);
        Display("Image After Translation", imageAfterTranslation);

        Matrix4x4 singleMoT = translationMatrix * scaleMatrix * rotationMatrix;
        Display("Single Matrix of Transformations", singleMoT);
        Display("Image After Single MoT (should match Image After Translation)", MatrixTransform(singleMoT, verts));

        Matrix4x4 viewMatrix = Matrix4x4.LookAt(cameraPosition, cameraTarget, cameraUp.normalized).inverse;
        Display("View Matrix", viewMatrix);
        List<Vector4> imageAfterView = MatrixTransform(viewMatrix, imageAfterTranslation);
        Display("Image After View", imageAfterView);

        Matrix4x4 projectionMatrix = Matrix4x4.Perspective(fieldOfView, aspectRatio, nearPlane, farPlane);
        Display("Projection Matrix", projectionMatrix);
        Display("Image After Projection", MatrixTransform(projectionMatrix, imageAfterView));

        Matrix4x4 everythingMatrix = projectionMatrix * viewMatrix * singleMoT;
        Display("Single Matrix for Everything", everythingMatrix);
        List<Vector4> finalImage = MatrixTransform(everythingMatrix, verts);
        Display("Final Image (should match Image After Projection)", finalImage);

        List<Vector2> projected = PerspectiveDivide(finalImage);
        Display("Projected 2D Points", projected);

        TestClip(new Vector2(0.2f, 0.3f), new Vector2(0.5f, -0.4f));   // fully inside
        TestClip(new Vector2(2f, 2f), new Vector2(3f, 1.5f));          // fully outside one side
        TestClip(new Vector2(-2f, 0f), new Vector2(2f, 0f));           // horizontal
        TestClip(new Vector2(0f, 3f), new Vector2(0f, -3f));           // vertical
        TestClip(new Vector2(2.4f, 2f), new Vector2(-0.9f, -1.5f));    // diagonal
        TestClip(new Vector2(-1.5f, 1.8f), new Vector2(1.8f, 1.5f));   // passes outside the corner

        int lineCount = 0, pixelCount = 0;
        foreach (Vector3Int face in myModel.faces)
        {
            foreach (Vector2Int edge in new[] { new Vector2Int(face.x, face.y), new Vector2Int(face.y, face.z), new Vector2Int(face.z, face.x) })
            {
                Vector2 start = projected[edge.x];
                Vector2 end = projected[edge.y];
                if (LineClip(ref start, ref end))
                {
                    lineCount++;
                    pixelCount += Bresenham(Pixelize(start), Pixelize(end)).Count;
                }
            }
        }
        print($"Drew {lineCount} clipped edges using {pixelCount} pixels");
    }

    private void TestClip(Vector2 start, Vector2 end)
    {
        string before = "Line " + start + " to " + end;

        if (LineClip(ref start, ref end))
            print(before + " accepted, clipped to " + start + " to " + end);
        else
            print(before + " rejected");
    }

    private void Display(string name, Matrix4x4 matrix)
    {
        print($"===== {name} =====");
        for (int i = 0; i < 4; i++)
            print(matrix.GetRow(i));
    }

    private void Display(string name, List<Vector4> verts)
    {
        print($"===== {name} =====");
        foreach (Vector4 v in verts)
            print(v);
    }

    private void Display(string name, List<Vector2> points)
    {
        print($"===== {name} =====");
        foreach (Vector2 p in points)
            print($"{p.x:F4}, {p.y:F4}");
    }
}