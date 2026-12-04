using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using HouseBuilder.Core.World.Geometry;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace HouseBuilder.Presentation.Unity.Mesh
{
    /// <summary>
    /// IMP-04 (S4) prototype, launch mode "mesh" (extra hbscene=base|stress). Builds walls, floors and colliders from
    /// domain topology (WallGraph.Normalize + RoomDetector.Detect), measures build time, raycast correctness and frame
    /// time on device, then stays interactive: tap = select, one-finger drag on floor = wall preview (250 mm grid,
    /// no mutation), pinch = zoom, two-finger drag = pan, two-finger twist = orbit, one-finger drag elsewhere = orbit.
    /// Domain stays in integer mm; conversion to metres happens only here.
    /// </summary>
    public sealed class MeshProbe : MonoBehaviour
    {
        private const float MmToM = 0.001f;
        private const float WallThicknessMm = 200f;
        private const float WallHeightMm = 2700f;
        private const float CutawayScale = 0.25f;
        private const long GridMm = 250;

        private sealed class WallInfo
        {
            public string Id;
            public Point2 A, B;
            public GameObject Go;
            public MeshRenderer Renderer;
        }

        private sealed class RoomInfo
        {
            public string Id;
            public DetectedRoom Room;
            public GameObject Go;
            public MeshRenderer Renderer;
        }

        private readonly List<WallInfo> _walls = new List<WallInfo>();
        private readonly List<RoomInfo> _rooms = new List<RoomInfo>();
        private readonly List<string> _log = new List<string>();
        private Material _wallMat, _floorMat, _selectedMat, _previewMat;
        private Camera _cam;
        private Vector3 _center;
        private float _yaw = 30f, _pitch = 55f, _distance = 20f;
        private Vector3 _target;
        private bool _interactive;
        private bool _active;
        private string _scene;
        private float _extentM;

        private HbDomainTag _selected;
        private Material _selectedPrev;
        private string _selectedInfo = "";
        private GameObject _preview;
        private string _previewInfo = "";
        private float _fps;

        private void Start()
        {
            if (HbLaunchMode.Mode != HbLaunchMode.Mesh) return;
            _active = true;
            _scene = HbLaunchMode.Scene == HbTestScenes.Stress ? HbTestScenes.Stress : HbTestScenes.Base;
            Application.targetFrameRate = 60;
            QualitySettings.vSyncCount = 0;
            StartCoroutine(Run());
        }

        private void Log(string text)
        {
            string line = "[HB-MESH] " + text;
            Debug.Log(line);
            _log.Add(line);
            if (_log.Count > 14) _log.RemoveAt(0);
        }

        private static string F(double v) => v.ToString("F1", CultureInfo.InvariantCulture);

        private IEnumerator Run()
        {
            Log("START scene=" + _scene + " device=" + SystemInfo.deviceModel + " gpu=" + SystemInfo.graphicsDeviceName +
                " api=" + SystemInfo.graphicsDeviceType + " screen=" + Screen.width + "x" + Screen.height +
                " quality=" + QualitySettings.names[QualitySettings.GetQualityLevel()] + " shadows=" + QualitySettings.shadows +
                " targetFps=" + Application.targetFrameRate);
            LoadMaterials();
            _cam = Camera.main;
            if (_cam == null) _cam = new GameObject("Main Camera").AddComponent<Camera>();
            yield return null;

            // ---- topology (domain) ----
            var input = HbTestScenes.Build(_scene);
            var sw = Stopwatch.StartNew();
            var graph = WallGraph.Normalize(input, GeometryProfile.Default);
            double normalizeMs = sw.Elapsed.TotalMilliseconds;
            if (!graph.IsOk)
            {
                Log("FAIL normalize error=" + graph.Error + " segments=" + input.Count);
                yield break;
            }
            sw.Restart();
            var rooms = RoomDetector.Detect(graph.Value);
            double detectMs = sw.Elapsed.TotalMilliseconds;
            Log("TOPOLOGY segmentsIn=" + input.Count + " nodes=" + graph.Value.Nodes.Count + " edges=" + graph.Value.Edges.Count +
                " rooms=" + rooms.Count + " normalizeMs=" + F(normalizeMs) + " detectMs=" + F(detectMs));
            yield return null;

            // ---- meshes ----
            var root = new GameObject("HB-World").transform;
            int vertices = 0, triangles = 0, floorFallbacks = 0, areaMismatch = 0;
            var wallMeshes = new List<UnityEngine.Mesh>();
            var floorMeshes = new List<UnityEngine.Mesh>();
            sw.Restart();
            var nodes = graph.Value.Nodes;
            for (int e = 0; e < graph.Value.Edges.Count; e++)
            {
                var edge = graph.Value.Edges[e];
                var w = new WallInfo { Id = "wall:e" + e + ":s" + edge.Source, A = nodes[edge.A], B = nodes[edge.B] };
                var mesh = WallMesh(w.A, w.B, out Vector3 pivot);
                vertices += mesh.vertexCount;
                triangles += mesh.triangles.Length / 3;
                w.Go = NewPiece(root, w.Id, HbDomainTag.Wall, e, mesh, _wallMat, pivot, out w.Renderer);
                wallMeshes.Add(mesh);
                _walls.Add(w);
            }
            for (int r = 0; r < rooms.Count; r++)
            {
                var room = rooms[r];
                var tri = FloorTriangulator.Triangulate(room.Boundary, room.Holes);
                floorFallbacks += tri.Fallbacks;
                if (Math.Abs(FloorTriangulator.TriangleArea2Sum(tri) - room.NetArea2) > 0.5) areaMismatch++;
                var mesh = FloorMesh(tri);
                vertices += mesh.vertexCount;
                triangles += mesh.triangles.Length / 3;
                var info = new RoomInfo { Id = "room:" + r, Room = room };
                info.Go = NewPiece(root, info.Id, HbDomainTag.Floor, r, mesh, _floorMat, Vector3.zero, out info.Renderer);
                var block = new MaterialPropertyBlock();
                float h = (r * 0.137f) % 1f;
                block.SetColor("_Color", Color.HSVToRGB(h, 0.25f, 0.9f));
                info.Renderer.SetPropertyBlock(block);
                floorMeshes.Add(mesh);
                _rooms.Add(info);
            }
            double meshMs = sw.Elapsed.TotalMilliseconds;

            sw.Restart();
            for (int i = 0; i < _walls.Count; i++) _walls[i].Go.AddComponent<MeshCollider>().sharedMesh = wallMeshes[i];
            for (int i = 0; i < _rooms.Count; i++) _rooms[i].Go.AddComponent<MeshCollider>().sharedMesh = floorMeshes[i];
            Physics.SyncTransforms();
            double colliderMs = sw.Elapsed.TotalMilliseconds;
            Log("BUILD walls=" + _walls.Count + " floors=" + _rooms.Count + " vertices=" + vertices + " triangles=" + triangles +
                " meshMs=" + F(meshMs) + " colliderMs=" + F(colliderMs) + " totalMs=" + F(normalizeMs + detectMs + meshMs + colliderMs) +
                " floorAreaMismatch=" + areaMismatch + " earFallbacks=" + floorFallbacks);

            // ---- camera ----
            long maxX = 0, maxZ = 0;
            foreach (var n in nodes)
            {
                if (n.X > maxX) maxX = n.X;
                if (n.Z > maxZ) maxZ = n.Z;
            }
            _center = new Vector3(maxX * MmToM / 2f, 0f, maxZ * MmToM / 2f);
            _target = _center;
            _extentM = Mathf.Max(maxX, maxZ) * MmToM;
            // Portrait screens are narrow: back the camera off so the whole house fits horizontally.
            _distance = _extentM * 1.25f / Mathf.Clamp(_cam.aspect * 1.3f, 0.5f, 1f);
            ApplyCamera();
            UpdateCutaway();
            yield return null;
            yield return null;

            if (HbLaunchMode.FromMenu)
            {
                // Opened from the start menu: hand the camera to the user right away (no orbit, no measurement).
                Log("DONE scene=" + _scene + " interactive=menu");
                _interactive = true;
                yield break;
            }

            // ---- raycast correctness ----
            RaycastCheck(200);
            yield return null;

            // ---- frame time while slowly orbiting ----
            const int frames = 600;
            var dt = new double[frames];
            for (int i = 0; i < 30; i++)
            {
                _yaw += 0.6f;
                ApplyCamera();
                UpdateCutaway();
                yield return null;
            }
            for (int i = 0; i < frames; i++)
            {
                _yaw += 0.6f;
                ApplyCamera();
                UpdateCutaway();
                yield return null;
                dt[i] = Time.unscaledDeltaTime * 1000.0;
            }
            var sorted = (double[])dt.Clone();
            Array.Sort(sorted);
            double sum = 0;
            foreach (var d in dt) sum += d;
            Log("FRAMES n=" + frames + " p50Ms=" + F(Pct(sorted, 0.50)) + " p95Ms=" + F(Pct(sorted, 0.95)) + " p99Ms=" + F(Pct(sorted, 0.99)) +
                " maxMs=" + F(sorted[frames - 1]) + " avgFps=" + F(frames * 1000.0 / sum) + " renderers=" + (_walls.Count + _rooms.Count));

            RaycastCheck(200);
            Log("DONE scene=" + _scene);
            _interactive = true;
        }

        private static double Pct(double[] sorted, double p)
        {
            int rank = (int)Math.Ceiling(p * sorted.Length);
            return sorted[Math.Max(0, Math.Min(sorted.Length - 1, rank - 1))];
        }

        // ---------- materials and meshes ----------

        private void LoadMaterials()
        {
            _wallMat = Resources.Load<Material>("HbMesh/Wall");
            _floorMat = Resources.Load<Material>("HbMesh/Floor");
            _selectedMat = Resources.Load<Material>("HbMesh/Selected");
            _previewMat = Resources.Load<Material>("HbMesh/Preview");
            if (_wallMat == null || _floorMat == null || _selectedMat == null || _previewMat == null)
                Log("WARN materials missing in Resources/HbMesh (wall=" + (_wallMat != null) + " floor=" + (_floorMat != null) + ")");
        }

        private static GameObject NewPiece(Transform root, string id, string kind, int index, UnityEngine.Mesh mesh, Material mat, Vector3 pivot, out MeshRenderer renderer)
        {
            var go = new GameObject(id);
            go.transform.SetParent(root, false);
            go.transform.localPosition = pivot;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = mat;
            var tag = go.AddComponent<HbDomainTag>();
            tag.Kind = kind;
            tag.DomainId = id;
            tag.Index = index;
            return go;
        }

        /// <summary>Box along the segment centreline, local to its midpoint at floor level (so cutaway can scale Y).</summary>
        private static UnityEngine.Mesh WallMesh(Point2 a, Point2 b, out Vector3 pivot)
        {
            var pa = new Vector3(a.X * MmToM, 0f, a.Z * MmToM);
            var pb = new Vector3(b.X * MmToM, 0f, b.Z * MmToM);
            pivot = (pa + pb) * 0.5f;
            Vector3 dir = (pb - pa).normalized;
            Vector3 n = new Vector3(-dir.z, 0f, dir.x) * (WallThicknessMm * MmToM * 0.5f);
            float h = WallHeightMm * MmToM;
            Vector3 up = new Vector3(0f, h, 0f);
            pa -= pivot;
            pb -= pivot;
            Vector3 a0 = pa + n, a1 = pa - n, b0 = pb + n, b1 = pb - n;

            var v = new List<Vector3>(24);
            var nrm = new List<Vector3>(24);
            var t = new List<int>(36);
            Quad(v, nrm, t, a0, b0, b0 + up, a0 + up, n.normalized);
            Quad(v, nrm, t, b1, a1, a1 + up, b1 + up, -n.normalized);
            Quad(v, nrm, t, a1, a0, a0 + up, a1 + up, -dir);
            Quad(v, nrm, t, b0, b1, b1 + up, b0 + up, dir);
            Quad(v, nrm, t, a0 + up, b0 + up, b1 + up, a1 + up, Vector3.up);
            Quad(v, nrm, t, a1, b1, b0, a0, Vector3.down);
            var mesh = new UnityEngine.Mesh();
            mesh.SetVertices(v);
            mesh.SetNormals(nrm);
            mesh.SetTriangles(t, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        /// <summary>Adds a quad facing <paramref name="outward"/> (Unity front faces are clockwise as seen from the front).</summary>
        private static void Quad(List<Vector3> v, List<Vector3> nrm, List<int> t, Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3 outward)
        {
            int i = v.Count;
            v.Add(p0); v.Add(p1); v.Add(p2); v.Add(p3);
            for (int k = 0; k < 4; k++) nrm.Add(outward);
            bool flip = Vector3.Dot(Vector3.Cross(p1 - p0, p2 - p0), outward) < 0f;
            if (!flip)
            {
                t.Add(i); t.Add(i + 1); t.Add(i + 2);
                t.Add(i); t.Add(i + 2); t.Add(i + 3);
            }
            else
            {
                t.Add(i); t.Add(i + 2); t.Add(i + 1);
                t.Add(i); t.Add(i + 3); t.Add(i + 2);
            }
        }

        private static UnityEngine.Mesh FloorMesh(FloorTriangulator.Result tri)
        {
            var v = new List<Vector3>(tri.Vertices.Count);
            var nrm = new List<Vector3>(tri.Vertices.Count);
            foreach (var p in tri.Vertices)
            {
                v.Add(new Vector3(p.X * MmToM, 0f, p.Z * MmToM));
                nrm.Add(Vector3.up);
            }
            var t = new List<int>(tri.Triangles.Count);
            for (int i = 0; i < tri.Triangles.Count; i += 3)
            {
                // CCW in domain (x, z) seen from above is counter-clockwise on screen; Unity front faces are clockwise.
                t.Add(tri.Triangles[i]);
                t.Add(tri.Triangles[i + 2]);
                t.Add(tri.Triangles[i + 1]);
            }
            var mesh = new UnityEngine.Mesh();
            if (v.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(v);
            mesh.SetNormals(nrm);
            mesh.SetTriangles(t, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        // ---------- camera and cutaway ----------

        private void ApplyCamera()
        {
            _pitch = Mathf.Clamp(_pitch, 15f, 85f);
            _distance = Mathf.Clamp(_distance, 3f, Mathf.Max(10f, _extentM * 3f));
            var rot = Quaternion.Euler(_pitch, _yaw, 0f);
            _cam.transform.position = _target + rot * new Vector3(0f, 0f, -_distance);
            _cam.transform.rotation = rot;
            _cam.nearClipPlane = 0.1f;
            _cam.farClipPlane = Mathf.Max(200f, _extentM * 6f);
        }

        /// <summary>Walls whose midpoint lies on the camera side of the house centre are lowered to 25% height.</summary>
        private void UpdateCutaway()
        {
            Vector3 toCam = _cam.transform.position - _center;
            toCam.y = 0f;
            if (toCam.sqrMagnitude < 1e-6f) return;
            toCam.Normalize();
            foreach (var w in _walls)
            {
                Vector3 rel = w.Go.transform.localPosition - _center;
                rel.y = 0f;
                float s = Vector3.Dot(rel, toCam) > 0.25f ? CutawayScale : 1f;
                var ls = w.Go.transform.localScale;
                if (!Mathf.Approximately(ls.y, s)) w.Go.transform.localScale = new Vector3(1f, s, 1f);
            }
        }

        // ---------- raycast correctness ----------

        private void RaycastCheck(int wanted)
        {
            Physics.SyncTransforms();
            var rng = new System.Random(1234);
            int hits = 0, tries = 0, wallHits = 0, floorHits = 0, mismatch = 0, ambiguous = 0;
            var samples = new List<string>();
            while (hits < wanted && tries < wanted * 50)
            {
                tries++;
                var sp = new Vector3((float)rng.NextDouble() * Screen.width, (float)rng.NextDouble() * Screen.height, 0f);
                if (!Physics.Raycast(_cam.ScreenPointToRay(sp), out var hit, 1000f)) continue;
                var tag = hit.collider.GetComponent<HbDomainTag>();
                if (tag == null) continue;
                hits++;
                double x = hit.point.x / MmToM, z = hit.point.z / MmToM;
                List<string> expected;
                if (tag.Kind == HbDomainTag.Wall)
                {
                    wallHits++;
                    expected = WallsNear(x, z, WallThicknessMm / 2.0 + 2.0);
                }
                else
                {
                    floorHits++;
                    expected = RoomsContaining(x, z);
                }
                if (expected.Count > 1) ambiguous++;
                if (!expected.Contains(tag.DomainId))
                {
                    mismatch++;
                    if (samples.Count < 5)
                        samples.Add(tag.DomainId + "@(" + F(x) + "," + F(z) + ",y=" + hit.point.y.ToString("F3", CultureInfo.InvariantCulture) + ")->[" + string.Join("|", expected) + "]");
                }
            }
            Log("RAYCAST hits=" + hits + " tries=" + tries + " walls=" + wallHits + " floors=" + floorHits + " mismatch=" + mismatch +
                " multiCandidate=" + ambiguous + (samples.Count > 0 ? " samples=" + string.Join(";", samples) : ""));
        }

        private List<string> WallsNear(double x, double z, double maxDistMm)
        {
            var r = new List<string>();
            foreach (var w in _walls)
            {
                if (DistanceToSegment(x, z, w.A, w.B) <= maxDistMm) r.Add(w.Id);
            }
            return r;
        }

        private static double DistanceToSegment(double x, double z, Point2 a, Point2 b)
        {
            double dx = b.X - a.X, dz = b.Z - a.Z;
            double len2 = dx * dx + dz * dz;
            double t = len2 > 0 ? ((x - a.X) * dx + (z - a.Z) * dz) / len2 : 0;
            t = Math.Max(0, Math.Min(1, t));
            double px = a.X + t * dx - x, pz = a.Z + t * dz - z;
            return Math.Sqrt(px * px + pz * pz);
        }

        private List<string> RoomsContaining(double x, double z)
        {
            var r = new List<string>();
            foreach (var room in _rooms)
            {
                if (!FloorTriangulator.Contains(room.Room.Boundary, x, z)) continue;
                bool inHole = false;
                foreach (var h in room.Room.Holes)
                    if (FloorTriangulator.Contains(h, x, z)) { inHole = true; break; }
                if (!inHole) r.Add(room.Id);
            }
            return r;
        }

        // ---------- touch ----------

        private Vector2 _touchStart;
        private bool _touchMoved;
        private bool _dragOnFloor;
        private Vector3 _dragStartWorld;
        private float _prevPinch, _prevAngle;
        private Vector2 _prevMid;
        private bool _ignoreGesture;

        private void Update()
        {
            if (!_active) return;
            _fps = Mathf.Lerp(_fps, 1f / Mathf.Max(1e-4f, Time.unscaledDeltaTime), 0.05f);
            if (!_interactive) return;

            // A gesture that starts on the "Меню" button belongs to the button only.
            if (Input.touchCount > 0 && Input.GetTouch(0).phase == TouchPhase.Began)
                _ignoreGesture = Input.touchCount == 1 && StartMenu.IsOnMenuButton(Input.GetTouch(0).position);
            if (Input.touchCount == 0) { _ignoreGesture = false; return; }
            if (_ignoreGesture) return;

            if (Input.touchCount == 1)
            {
                var t = Input.GetTouch(0);
                if (t.phase == TouchPhase.Began)
                {
                    _touchStart = t.position;
                    _touchMoved = false;
                    _dragOnFloor = false;
                    if (Physics.Raycast(_cam.ScreenPointToRay(t.position), out var hit, 1000f))
                    {
                        var tag = hit.collider.GetComponent<HbDomainTag>();
                        if (tag != null && tag.Kind == HbDomainTag.Floor && GroundPoint(t.position, out _dragStartWorld)) _dragOnFloor = true;
                    }
                }
                else if (t.phase == TouchPhase.Moved)
                {
                    if ((t.position - _touchStart).magnitude > 20f) _touchMoved = true;
                    if (!_touchMoved) return;
                    if (_dragOnFloor) UpdatePreview(t.position);
                    else
                    {
                        _yaw += t.deltaPosition.x * 0.2f;
                        _pitch -= t.deltaPosition.y * 0.2f;
                        ApplyCamera();
                        UpdateCutaway();
                    }
                }
                else if (t.phase == TouchPhase.Ended)
                {
                    if (!_touchMoved) Select(t.position);
                    else if (_dragOnFloor) EndPreview();
                }
            }
            else if (Input.touchCount >= 2)
            {
                var t0 = Input.GetTouch(0);
                var t1 = Input.GetTouch(1);
                float pinch = (t0.position - t1.position).magnitude;
                float angle = Mathf.Atan2(t1.position.y - t0.position.y, t1.position.x - t0.position.x) * Mathf.Rad2Deg;
                Vector2 mid = (t0.position + t1.position) * 0.5f;
                if (t0.phase == TouchPhase.Began || t1.phase == TouchPhase.Began)
                {
                    _prevPinch = pinch;
                    _prevAngle = angle;
                    _prevMid = mid;
                    if (_preview != null) _preview.SetActive(false);
                    _dragOnFloor = false;
                    _touchMoved = true;
                    return;
                }
                if (_prevPinch > 1f && pinch > 1f) _distance *= _prevPinch / pinch;
                _yaw -= Mathf.DeltaAngle(_prevAngle, angle);
                Vector2 d = mid - _prevMid;
                float metresPerPixel = _distance / Mathf.Max(1f, Screen.height) * 1.5f;
                Vector3 right = _cam.transform.right;
                right.y = 0f;
                Vector3 fwd = Vector3.Cross(right, Vector3.up);
                _target -= (right.normalized * d.x - fwd.normalized * d.y) * metresPerPixel;
                _prevPinch = pinch;
                _prevAngle = angle;
                _prevMid = mid;
                ApplyCamera();
                UpdateCutaway();
            }
        }

        private bool GroundPoint(Vector2 screen, out Vector3 world)
        {
            var ray = _cam.ScreenPointToRay(screen);
            var plane = new Plane(Vector3.up, Vector3.zero);
            if (plane.Raycast(ray, out float enter))
            {
                world = ray.GetPoint(enter);
                return true;
            }
            world = Vector3.zero;
            return false;
        }

        private static Point2 SnapMm(Vector3 world) =>
            new Point2((long)Math.Round(world.x / MmToM / GridMm) * GridMm, (long)Math.Round(world.z / MmToM / GridMm) * GridMm);

        private void UpdatePreview(Vector2 screen)
        {
            if (!GroundPoint(screen, out var now)) return;
            Point2 a = SnapMm(_dragStartWorld), b = SnapMm(now);
            if (_preview == null)
            {
                _preview = new GameObject("HB-WallPreview");
                _preview.AddComponent<MeshFilter>();
                _preview.AddComponent<MeshRenderer>().sharedMaterial = _previewMat;
            }
            long dx = b.X - a.X, dz = b.Z - a.Z;
            double len = Math.Sqrt((double)dx * dx + (double)dz * dz);
            if (len < GridMm)
            {
                _preview.SetActive(false);
                _previewInfo = "preview: too short";
                return;
            }
            _preview.SetActive(true);
            var mesh = WallMesh(a, b, out var pivot);
            var mf = _preview.GetComponent<MeshFilter>();
            if (mf.sharedMesh != null) Destroy(mf.sharedMesh);
            mf.sharedMesh = mesh;
            _preview.transform.position = pivot;
            _previewInfo = "preview wall " + a + " -> " + b + " len=" + F(len) + " mm (not applied)";
        }

        private void EndPreview()
        {
            if (_preview != null && _preview.activeSelf) Log("PREVIEW " + _previewInfo);
            if (_preview != null) _preview.SetActive(false);
            _previewInfo = "";
        }

        private void Select(Vector2 screen)
        {
            if (_selected != null)
            {
                _selected.GetComponent<MeshRenderer>().sharedMaterial = _selectedPrev;
                _selected = null;
            }
            if (!Physics.Raycast(_cam.ScreenPointToRay(screen), out var hit, 1000f))
            {
                _selectedInfo = "nothing";
                return;
            }
            var tag = hit.collider.GetComponent<HbDomainTag>();
            if (tag == null) return;
            var r = tag.GetComponent<MeshRenderer>();
            _selectedPrev = r.sharedMaterial;
            r.sharedMaterial = _selectedMat;
            _selected = tag;
            if (tag.Kind == HbDomainTag.Wall)
            {
                var w = _walls[tag.Index];
                double len = Math.Sqrt(Math.Pow(w.B.X - w.A.X, 2) + Math.Pow(w.B.Z - w.A.Z, 2));
                _selectedInfo = "wall " + tag.DomainId + " " + w.A + "->" + w.B + " len=" + F(len) + " mm";
            }
            else
            {
                var room = _rooms[tag.Index].Room;
                _selectedInfo = "floor " + tag.DomainId + " area=" + F(room.NetAreaMm2 / 1e6) + " m2 holes=" + room.Holes.Count;
            }
            Log("SELECT " + _selectedInfo);
        }

        // ---------- HUD ----------

        private GUIStyle _style;
        private GUIStyle _hint;

        private void OnGUI()
        {
            if (!_active) return;
            if (_style == null)
            {
                _style = new GUIStyle(GUI.skin.label) { fontSize = Mathf.Max(14, Mathf.Min(Screen.width, Screen.height) / 45), wordWrap = true };
                _hint = new GUIStyle(GUI.skin.label) { fontSize = Mathf.Max(20, Mathf.Min(Screen.width, Screen.height) / 30), wordWrap = true };
            }
            if (!_interactive)
            {
                // Automated measurement (or building): full log overlay.
                GUILayout.BeginArea(new Rect(20, 40, Screen.width - 40, Screen.height - 60));
                GUILayout.Label("HB MESH " + _scene + " (measuring...)  fps " + F(_fps), _style);
                foreach (var l in _log) GUILayout.Label(l, _style);
                GUILayout.EndArea();
                return;
            }
            // Interactive: compact hint only; the measurement log stays in logcat.
            var menu = StartMenu.MenuButtonRect();
            GUILayout.BeginArea(new Rect(30, 30, menu.x - 60, Screen.height - 60));
            GUILayout.Label("Тап — выбрать, протяжка — стена, щипок — зум, два пальца — вращение", _hint);
            if (_selectedInfo.Length > 0) GUILayout.Label("Выбрано: " + _selectedInfo, _style);
            if (_previewInfo.Length > 0) GUILayout.Label(_previewInfo, _style);
            GUILayout.Label("fps " + F(_fps), _style);
            GUILayout.EndArea();
            StartMenu.DrawMenuButton();
        }
    }
}
