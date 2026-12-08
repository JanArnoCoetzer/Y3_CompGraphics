using System.Collections.Generic;
using System.Diagnostics;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

public class Graphics_Pipeline : MonoBehaviour
{
    // ________Inspector________

    [Header("Scene References")]
    public Texture2D textureFile;
    public GameObject ScreenGO;

    [Header("Settings")]
    public int textureSize = 1024;
    public bool drawWireframe = false;

    [Header("Background")]
    public Color skyTopColor = new Color32(88, 112, 148, 255);
    public Color skyHorizonColor = new Color32(214, 224, 224, 255);
    public Color groundColor = new Color32(104, 98, 92, 255);
    [Range(0f, 1f)] public float horizonHeight = 0.5f;
    [Range(0.1f, 3f)] public float skyCurve = 0.7f;
    [Range(0f, 0.1f)] public float horizonBlend = 0.015f;

    [Header("RuntimeVars")]
    public float DeltaTime;
    public int frameRate;

    [Header("Model Settings")]
    public float rotationrate = 1f;

    public float Roughness = 32f;

    [Header("Camera Settings")]
    public float fieldOfView = 60f;
    public float nearPlane = 0.3f;
    public float farPlane = 1000f;

    [Header("Light Settings")]
    public bool useLighting = true;
    public Color lightColor = Color.white;
    public Vector3 lightPosition = new Vector3(0, 10, 0);
    [Range(0.0f, 1f)] public float ambientStr = 0.2f;
    [Range(0.0f, 1f)] public float diffuseStr = 0.8f;

    [Header("Post Process")]
    public bool usePostProcess = true;



    // ________Fields________

    private Model myModel;
    private Texture2D screenTexture;
    private Color32[] clear32;
    private Color32[] frameBuffer;
    private Color32[] source32;
    private float[] zBuffer;
    private Color32[] postProcessBuffer;
    private int sourceWidth;
    private int sourceHeight;
    private float angle = 0f;
    private long lastTimestamp;
    private static readonly Color32 lineColour = new Color32(255, 0, 0, 255);

    // per-frame data shared between passes
    private Matrix4x4 worldMatrix, viewMatrix, projectionMatrix, clipMatrix;
    private List<Vector4> worldVerts, clipVerts;
    private List<Vector2> projected;
    private Vector3[] faceLight;

    // Demo camera / transform values (used by RunPipelineDemo)
    private float rotationAngle = 30f;
    private Vector3 rotationAxis = new Vector3(0.935674292f, 0.249513145f, 0.249513145f);
    private Vector3 scaleBy = new Vector3(3, 1, 4);
    private Vector3 translateBy = new Vector3(-5, 4, 5);
    private Vector3 cameraPosition = new Vector3(17, 7, 54);
    private Vector3 cameraTarget = new Vector3(4, 3, 4);
    private Vector3 cameraUp = new Vector3(0.30656967f, 0.245255736f, 0.919709009f);
    private float aspectRatio = 16f / 9f;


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

        BuildBackground();
        frameBuffer = new Color32[count];
        zBuffer = new float[count];

        frameBuffer = new Color32[count];
        zBuffer = new float[count];
        postProcessBuffer = new Color32[count];

        source32 = textureFile.GetPixels32();
        sourceWidth = textureFile.width;
        sourceHeight = textureFile.height;

        // The frame looked dull, so it goes in the emissive slot of the material
        // and the base colour is set to black so scene lighting adds nothing.
        SetupScreenMaterial();
    }

    private void SetupScreenMaterial()
    {
        Material mat = ScreenGO.GetComponent<Renderer>().material;

        // Frame goes in the emission slot
        mat.EnableKeyword("_EMISSION");
        mat.SetTexture("_EmissionMap", screenTexture);
        mat.SetColor("_EmissionColor", Color.white);
        mat.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;

        // Base colour black, so scene lighting adds nothing
        if (mat.HasProperty("_BaseColor")) mat.SetColor("_BaseColor", Color.black);   // URP Lit
        if (mat.HasProperty("_Color")) mat.SetColor("_Color", Color.black);           // Built-in Standard

        // No shiny highlights
        if (mat.HasProperty("_Smoothness")) mat.SetFloat("_Smoothness", 0f);          // URP Lit
        if (mat.HasProperty("_Glossiness")) mat.SetFloat("_Glossiness", 0f);          // Built-in Standard
        if (mat.HasProperty("_Metallic")) mat.SetFloat("_Metallic", 0f);
    }

    private void BuildBackground()
    {
        int count = textureSize * textureSize;
        clear32 = new Color32[count];

        for (int y = 0; y < textureSize; y++)
        {
            // Flipped: row 0 gets height 1, the last row gets height 0
            float height = 1f - y / (float)(textureSize - 1);

            // Sky: pale at the horizon, blending to the top colour
            float skyAmount = Mathf.Clamp01((height - horizonHeight) / (1f - horizonHeight));
            Color sky = Color.Lerp(skyHorizonColor, skyTopColor, Mathf.Pow(skyAmount, skyCurve));

            // Soft edge between ground and sky, centred on the horizon
            float edge = Mathf.Clamp01((height - horizonHeight) / Mathf.Max(horizonBlend, 0.0001f) + 0.5f);
            Color32 rowColour = Color.Lerp(groundColor, sky, Mathf.SmoothStep(0f, 1f, edge));

            int rowStart = y * textureSize;
            for (int x = 0; x < textureSize; x++)
                clear32[rowStart + x] = rowColour;
        }
    }


    // ________Update (runs the passes in order)________

    void Update()
    {
        UpdateDeltaTime();

        angle += rotationrate * DeltaTime;

        BuildMatrices();                    // pass 1: matrices

        TransformVertices();                // pass 2: model space -> world space and clip space

        PerspectiveDividePass();            // pass 3: clip space -> viewport (-1..1)

        ClearBuffers();                     // pass 4: background colour and far depth

        if (useLighting) LightingPass();    // pass 5: one light value per face

        RasterisePass();                    // pass 6: textured, lit, depth-tested triangles

        if (drawWireframe) WireframePass(); // pass 7: optional edges

        if (usePostProcess) PostProcess();                     // pass 8: optional post-processing (not implemented yet)

        DisplayFrame();                     // pass 9: upload the frame to the screen texture
    }


    // ________Delta time________

    private void UpdateDeltaTime()
    {
        long TimeNow = Stopwatch.GetTimestamp();

        float ExactTime = (TimeNow - lastTimestamp) / (float)Stopwatch.Frequency;
       
        lastTimestamp = TimeNow;
        
        DeltaTime = ExactTime;
       
        frameRate = (int)(1f / ExactTime);   
        
    }


    // ________Pass 1: Matrices________

    private void BuildMatrices()
    {
        worldMatrix = Matrix4x4.TRS(new Vector3(0, 0, 10), Quaternion.AngleAxis(angle, Vector3.up), Vector3.one);
        viewMatrix = Matrix4x4.LookAt(Vector3.zero, new Vector3(0, 0, 10), Vector3.up).inverse;
        projectionMatrix = Matrix4x4.Perspective(fieldOfView, 1f, nearPlane, farPlane);
        clipMatrix = projectionMatrix * viewMatrix * worldMatrix;
    }


    // ________Pass 2: Transform vertices________

    private void TransformVertices()
    {
        List<Vector4> homogeneousVertices = Homog(myModel.vertices);
        worldVerts = MatrixTransform(worldMatrix, homogeneousVertices);   // needed for lighting
        clipVerts = MatrixTransform(clipMatrix, homogeneousVertices);     // needed for drawing
    }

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


    // ________Pass 3: Perspective divide________

    private void PerspectiveDividePass()
    {
        projected = PerspectiveDivide(clipVerts);
    }

    private List<Vector2> PerspectiveDivide(List<Vector4> verts)
    {
        // Unity's projection matrix puts -z into w, so dividing by w does x / -z and y / -z
        List<Vector2> hold = new List<Vector2>(verts.Count);
        foreach (Vector4 v in verts)
            hold.Add(new Vector2(v.x / v.w, v.y / v.w));
        return hold;
    }


    // ________Pass 4: Clear buffers________

    private void ClearBuffers()
    {
        System.Array.Copy(clear32, frameBuffer, clear32.Length);
        System.Array.Fill(zBuffer, farPlane);
    }


    // ________Pass 5: Lighting________
    // added a simple diffuse and specular lighting model, with ambient light.The specular is computed using the Phong reflection model.
    // no self shadow or checks so inside of the A gets lit up the same as outside through the letter
    //https://github.com/Robert-Sheehy/ComputerGraphics/blob/main/Lighting%20and%20HSR.docx
    private void LightingPass()
    {
        if (faceLight == null || faceLight.Length != myModel.faces.Count)
            faceLight = new Vector3[myModel.faces.Count];

        for (int i = 0; i < myModel.faces.Count; i++)
        {
            Vector3Int MFaces = myModel.faces[i];
            Vector3 VertexA = worldVerts[MFaces.x], VertexB = worldVerts[MFaces.y], VertexC = worldVerts[MFaces.z];

            Vector3 normal = Vector3.Cross(VertexB - VertexA, VertexC - VertexA).normalized;

            Vector3 centre = (VertexA + VertexB + VertexC) / 3f;
            Vector3 LVectorFromFace = (lightPosition - centre).normalized;
            Vector3 CVectorFromFace = (cameraPosition - centre).normalized;

            float diffuseLight = diffuseStr * Mathf.Max(0f, Vector3.Dot(normal, LVectorFromFace));

            float SpecularLight = ComputeSpecular(normal, LVectorFromFace, CVectorFromFace);
           
            float FaceBrightness = ambientStr + diffuseLight * SpecularLight;  

            faceLight[i] = new Vector3(
                lightColor.r * FaceBrightness,
                lightColor.g * FaceBrightness,
                lightColor.b * FaceBrightness);
        }
    }

    private float ComputeSpecular(Vector3 normal, Vector3 lightDir, Vector3 viewDir)
    {   
        Vector3 bounceDir= Vector3.Reflect(-lightDir, normal);
        float bounceAlighnment = Mathf.Max(0f, Vector3.Dot(viewDir, bounceDir));

        if (Vector3.Dot(normal, lightDir) <= 0f) return 0f;// light is behind the surface, so no specular

        return  Mathf.Pow(bounceAlighnment, Mathf.Clamp(Roughness, 0f, 1f));
    }


    // ________Pass 6: Rasterise triangles________

    private void RasterisePass()
    {
        for (int i = 0; i < myModel.faces.Count; i++)
        {
            Vector3Int face = myModel.faces[i];
            float wa = clipVerts[face.x].w, wb = clipVerts[face.y].w, wc = clipVerts[face.z].w;

            if (!(wa < 0 && wb < 0 && wc < 0)) continue;   // behind the camera

            Vector3Int tex = myModel.texture_index_list[i];
            DrawTexturedTriangle(
                Pixelize(projected[face.x]), Pixelize(projected[face.y]), Pixelize(projected[face.z]),
                myModel.texture_coordinates[tex.x], myModel.texture_coordinates[tex.y], myModel.texture_coordinates[tex.z],
                -wa, -wb, -wc,   // distance from the camera
                useLighting ? faceLight[i] : Vector3.one);   // Vector3.one = unchanged texel colour
        }
    }

    // Viewport (-1..1) to pixel coordinates, origin bottom-left
    private Vector2Int Pixelize(Vector2 v)
    {
        int max = textureSize - 1;
        return new Vector2Int(Mathf.RoundToInt((v.x + 1) / 2f * max),
                              Mathf.RoundToInt((v.y + 1) / 2f * max));
    }

    private void DrawTexturedTriangle(Vector2Int screenA, Vector2Int screenB, Vector2Int screenC,
                                      Vector2 uvA, Vector2 uvB, Vector2 uvC,
                                      float distanceA, float distanceB, float distanceC,
                                      Vector3 lightMultiplier)
    {
        // Edges from corner A to corners B and C (in pixels)
        float edgeABx = screenB.x - screenA.x, edgeABy = screenB.y - screenA.y;
        float edgeACx = screenC.x - screenA.x, edgeACy = screenC.y - screenA.y;

        // Twice the signed triangle area; zero means the triangle is edge-on
        float areaDenominator = edgeABx * edgeACy - edgeABy * edgeACx;
        if (Mathf.Approximately(areaDenominator, 0f)) return;
        float invAreaDenominator = 1f / areaDenominator;

        // 1/distance is linear in screen space, so interpolate that and invert per pixel
        float invDistanceA = 1f / distanceA, invDistanceB = 1f / distanceB, invDistanceC = 1f / distanceC;
        float invDistanceDeltaAB = invDistanceB - invDistanceA;
        float invDistanceDeltaAC = invDistanceC - invDistanceA;

        //I could not get warping with the texture to work properly, so I asked Ai to help fixing it:
        // AI Fix (texture warping fix): texture coordinates must NOT be interpolated
        // directly across the screen. Perspective makes distant parts of a triangle
        // appear smaller, so plain (affine) interpolation of uv makes the pattern bend
        // along each triangle's diagonal. Instead, uv/distance and 1/distance are both
        // linear in screen space. interpolate them with the same barycentric weights
        // and divide at each pixel (multiplying by pixelDepth, which equals
        // 1 / interpolated(1/distance)) to recover the true, perspective-correct uv.

        Vector2 uvOverDistanceA = uvA * invDistanceA;
        Vector2 uvOverDistanceDeltaAB = uvB * invDistanceB - uvOverDistanceA;
        Vector2 uvOverDistanceDeltaAC = uvC * invDistanceC - uvOverDistanceA;

        // Bounding box of the triangle, clamped to the screen
        int boxMinX = Mathf.Max(0, Mathf.Min(screenA.x, Mathf.Min(screenB.x, screenC.x)));
        int boxMaxX = Mathf.Min(textureSize - 1, Mathf.Max(screenA.x, Mathf.Max(screenB.x, screenC.x)));
        int boxMinY = Mathf.Max(0, Mathf.Min(screenA.y, Mathf.Min(screenB.y, screenC.y)));
        int boxMaxY = Mathf.Min(textureSize - 1, Mathf.Max(screenA.y, Mathf.Max(screenB.y, screenC.y)));

        // How much the weights change for each pixel step to the right
        float weightBStepX = edgeACy * invAreaDenominator;
        float weightCStepX = -edgeABy * invAreaDenominator;

        for (int pixelY = boxMinY; pixelY <= boxMaxY; pixelY++)
        {
            float offsetY = pixelY - screenA.y;
            float offsetX = boxMinX - screenA.x;

            // Barycentric weights of corners B and C at the start of this row
            float weightB = (offsetX * edgeACy - offsetY * edgeACx) * invAreaDenominator;
            float weightC = (edgeABx * offsetY - offsetX * edgeABy) * invAreaDenominator;
            int rowStart = pixelY * textureSize;

            for (int pixelX = boxMinX; pixelX <= boxMaxX; pixelX++, weightB += weightBStepX, weightC += weightCStepX)
            {
                // Outside the triangle
                if (weightB < 0f || weightC < 0f || weightB + weightC > 1f) continue;

                float invDistance = invDistanceA + weightB * invDistanceDeltaAB + weightC * invDistanceDeltaAC;
                float pixelDepth = 1f / invDistance;
                int pixelIndex = rowStart + pixelX;
                if (pixelDepth >= zBuffer[pixelIndex]) continue;   // something nearer is already there
                zBuffer[pixelIndex] = pixelDepth;

                // AI NOTE (texture warping fix): perspective-correct uv.
                // Interpolate uv/distance, then multiply by pixelDepth to undo the division.
                float texU = (uvOverDistanceA.x + weightB * uvOverDistanceDeltaAB.x + weightC * uvOverDistanceDeltaAC.x) * pixelDepth;
                float texV = (uvOverDistanceA.y + weightB * uvOverDistanceDeltaAB.y + weightC * uvOverDistanceDeltaAC.y) * pixelDepth;
                int texelX = Mathf.Clamp(Mathf.FloorToInt(texU * sourceWidth), 0, sourceWidth - 1);
                int texelY = Mathf.Clamp(Mathf.FloorToInt(texV * sourceHeight), 0, sourceHeight - 1);

                // Sample the texture and apply the light value
                Color32 texel = source32[texelY * sourceWidth + texelX];
                frameBuffer[pixelIndex] = new Color32(
                    (byte)Mathf.Clamp(texel.r * lightMultiplier.x, 0f, 255f),
                    (byte)Mathf.Clamp(texel.g * lightMultiplier.y, 0f, 255f),
                    (byte)Mathf.Clamp(texel.b * lightMultiplier.z, 0f, 255f),
                    texel.a);
            }
        }
    }


    // ________Pass 7: Wireframe (clipping and line drawing)________

    private void WireframePass()
    {
        foreach (Vector3Int f in myModel.faces)
        {
            bool a = clipVerts[f.x].w < 0, b = clipVerts[f.y].w < 0, c = clipVerts[f.z].w < 0;
            if (a && b) DrawClippedLine(projected[f.x], projected[f.y]);
            if (b && c) DrawClippedLine(projected[f.y], projected[f.z]);
            if (c && a) DrawClippedLine(projected[f.z], projected[f.x]);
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

    // Cohen-Sutherland line clipping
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


    // ________Pass 8: PostProcessing________
    //for AA tried Box(3x3) processing and did not run well looked very blurry.

    private void PostProcess()
    {
        int size = textureSize;

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int i = y * size + x;

                if (x == 0 || y == 0 || x == size - 1 || y == size - 1)
                {
                    postProcessBuffer[i] = frameBuffer[i];
                    continue;
                }

                //AA pass would have been here.

            }

        }
    }

    // ________Pass 9: Display frame________

    private void DisplayFrame()
    {
        screenTexture.SetPixels32(frameBuffer);
        screenTexture.Apply(false);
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

        List<Vector2> demoProjected = PerspectiveDivide(finalImage);
        Display("Projected 2D Points", demoProjected);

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
                Vector2 start = demoProjected[edge.x];
                Vector2 end = demoProjected[edge.y];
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

 /*
 * ________AI Disclosure________
 *
 * Tool used: Perplexity (AI assistant), December 2026.
 *
 * What the AI assisted with:
 *  - Structure: splitting the Update function into one function per pipeline pass
 *  - Texturing: identified the warping as affine uv interpolation and drafted the
 *    perspective-correct fix in DrawTexturedTriangle() (marked "AI NOTE")..
 */
}