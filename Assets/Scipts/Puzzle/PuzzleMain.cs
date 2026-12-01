using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

public class PuzzleMain : MonoBehaviour
{
    // Inspector settings for snapping, gaze time, door speed, and sound volume.
    [SerializeField, Min(0.05f)] float snapDistance = 0.2f;
    [SerializeField, Range(1f, 90f)] float artifactRotationTolerance = 15f;
    [SerializeField, Min(0.1f)] float gazeDwellSeconds = 2f;
    [SerializeField, Min(0.1f)] float doorAnimationDuration = 0.8f;
    [SerializeField, Range(0f, 1f)] float completionVolume = 0.35f;
    [SerializeField, Min(0.25f)] float gameStartDistance = 0.45f;
    [SerializeField] bool enableEditorMouseControls = true;
    [SerializeField, Min(1f)] float editorDragDistance = 10f;
    [SerializeField, Min(1f)] float editorRotationStep = 15f;
    [SerializeField, Min(0.1f)] float editorCameraMoveSpeed = 2f;
    [SerializeField, Min(0.01f)] float editorMouseLookSensitivity = 0.15f;
    [SerializeField, Min(0.01f)] float editorObjectMoveSpeed = 0.5f;

    // Movable objects are grouped by puzzle for placement checks.
    readonly List<PuzzleItem> keys = new List<PuzzleItem>();
    readonly List<PuzzleItem> artifactPieces = new List<PuzzleItem>();
    readonly List<PuzzleItem> books = new List<PuzzleItem>();
    readonly Dictionary<Color, Material> materials = new Dictionary<Color, Material>();

    // References to scene objects used during gameplay.
    Camera gameCamera;
    Transform cameraTransform;
    TextMesh instructionText;
    Transform keyDoor;
    Transform artifactDoor;
    Transform passageDoor;
    GameObject keyRoomRoot;
    GameObject keyPuzzleObjectsRoot;
    GameObject artifactRoot;
    GameObject firstRoomRoot;
    GameObject secondRoomRoot;
    GameObject bookPuzzleRoot;
    GameObject finalButtonRoot;
    Collider finalButtonCollider;
    AudioSource audioSource;
    AudioClip completionClip;
    float gazeTimer;
    int currentPuzzle = 1;
    bool keysCompleted;
    bool artifactCompleted;
    bool booksCompleted;
    bool gameCompleted;
    bool buttonReady;
    PuzzleItem editorDraggedItem;
    Plane editorDragPlane;
    Vector3 editorDragOffset;
    Vector3 editorDragVerticalOffset;
    float editorDragStartDistance;
    float editorDragDepthOffset;
    float editorCameraYaw;
    float editorCameraPitch;

    // Stores the components and target position for one puzzle object.
    sealed class PuzzleItem
    {
        public Transform transform;
        public XRGrabInteractable grabInteractable;
        public Rigidbody body;
        public Renderer[] renderers;
        public Vector3 targetPosition;
        public Quaternion targetRotation;
        public Color originalColor;
        public bool requiresRotation;
        public bool hasBeenGrabbed;
        public bool isPlaced;
    }

    void Start()
    {
        // Position the game in front of the active camera.
        Camera camera = Camera.main;
        if (camera == null)
            camera = FindAnyObjectByType<Camera>();

        if (camera == null)
        {
            Debug.LogError("PuzzleMain requires the camera from the existing XR rig.");
            enabled = false;
            return;
        }

        gameCamera = camera;
        cameraTransform = camera.transform;
        Vector3 forward = Vector3.ProjectOnPlane(cameraTransform.forward, Vector3.up).normalized;
        if (forward.sqrMagnitude < 0.01f)
            forward = Vector3.forward;

        transform.SetPositionAndRotation(
            cameraTransform.position + forward * gameStartDistance,
            Quaternion.LookRotation(forward, Vector3.up));

        if (FindAnyObjectByType<XRInteractionManager>() == null)
            gameObject.AddComponent<XRInteractionManager>();

        audioSource = gameObject.AddComponent<AudioSource>();
        audioSource.spatialBlend = 0f;
        completionClip = CreateCompletionClip();

        BuildInstructions();
        BuildKeysPuzzle();
        BuildArtifactPuzzle();
        BuildSecretPassage();
        SetInstruction("Place each key in the box with the matching shape.");
    }

    void Update()
    {
        if (IsEditorMouseTesting())
            UpdateEditorMouseControls();

        // Only the current puzzle is checked; later puzzles stay locked.
        if (currentPuzzle == 1)
        {
            UpdateItems(keys);
            if (AllPlaced(keys))
                CompleteKeysPuzzle();
        }
        else if (currentPuzzle == 2)
        {
            UpdateItems(artifactPieces);
            if (AllPlaced(artifactPieces))
                CompleteArtifactPuzzle();
        }
        else if (currentPuzzle == 3)
        {
            UpdateItems(books);
            if (AllPlaced(books))
                CompleteBooksPuzzle();
        }
        else if (currentPuzzle == 4 && buttonReady && !gameCompleted)
        {
            UpdateFinalButtonGaze();
        }
    }

    bool IsEditorMouseTesting()
    {
        return Application.isEditor && enableEditorMouseControls && !XRSettings.isDeviceActive;
    }

    void UpdateEditorMouseControls()
    {
        Keyboard keyboard = Keyboard.current;
        Mouse mouse = Mouse.current;
        if (keyboard == null || mouse == null)
        {
            ReleaseEditorDraggedItem();
            return;
        }

        UpdateEditorCameraControls(keyboard, mouse);

        bool dragHeld = keyboard.spaceKey.isPressed && mouse.leftButton.isPressed;
        if (editorDraggedItem == null && dragHeld && mouse.leftButton.wasPressedThisFrame)
            TryStartEditorDrag(mouse);

        if (editorDraggedItem == null)
            return;

        if (!dragHeld)
        {
            ReleaseEditorDraggedItem();
            return;
        }

        Vector3 planePosition = cameraTransform.position
            + cameraTransform.forward * (editorDragStartDistance + editorDragDepthOffset);
        editorDragPlane.SetNormalAndPosition(cameraTransform.forward, planePosition);
        Ray ray = gameCamera.ScreenPointToRay(mouse.position.ReadValue());
        if (editorDragPlane.Raycast(ray, out float distance))
        {
            editorDraggedItem.transform.position = ray.GetPoint(distance)
                + editorDragOffset + editorDragVerticalOffset;
        }

        float moveAmount = editorObjectMoveSpeed * Time.unscaledDeltaTime;
        if (keyboard.iKey.isPressed)
            editorDragDepthOffset += moveAmount;
        if (keyboard.kKey.isPressed)
            editorDragDepthOffset -= moveAmount;
        if (keyboard.rKey.isPressed)
            editorDragVerticalOffset += Vector3.up * moveAmount;
        if (keyboard.fKey.isPressed || keyboard.leftCtrlKey.isPressed)
            editorDragVerticalOffset -= Vector3.up * moveAmount;

        if (editorDraggedItem.requiresRotation)
        {
            if (keyboard.qKey.wasPressedThisFrame)
                editorDraggedItem.transform.Rotate(Vector3.forward, -editorRotationStep, Space.Self);
            if (keyboard.eKey.wasPressedThisFrame)
                editorDraggedItem.transform.Rotate(Vector3.forward, editorRotationStep, Space.Self);
        }
    }

    void UpdateEditorCameraControls(Keyboard keyboard, Mouse mouse)
    {
        if (mouse.rightButton.wasPressedThisFrame)
        {
            editorCameraYaw = cameraTransform.eulerAngles.y;
            editorCameraPitch = cameraTransform.eulerAngles.x;
            if (editorCameraPitch > 180f)
                editorCameraPitch -= 360f;
        }

        if (mouse.rightButton.isPressed)
        {
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
            Vector2 look = mouse.delta.ReadValue();
            editorCameraYaw += look.x * editorMouseLookSensitivity;
            editorCameraPitch = Mathf.Clamp(
                editorCameraPitch - look.y * editorMouseLookSensitivity, -85f, 85f);
            cameraTransform.rotation = Quaternion.Euler(editorCameraPitch, editorCameraYaw, 0f);
        }
        else
        {
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }

        Vector3 movement = Vector3.zero;
        Vector3 forward = Vector3.ProjectOnPlane(cameraTransform.forward, Vector3.up).normalized;
        Vector3 right = Vector3.ProjectOnPlane(cameraTransform.right, Vector3.up).normalized;

        if (keyboard.wKey.isPressed)
            movement += forward;
        if (keyboard.sKey.isPressed)
            movement -= forward;
        if (keyboard.dKey.isPressed)
            movement += right;
        if (keyboard.aKey.isPressed)
            movement -= right;
        if (editorDraggedItem == null && keyboard.rKey.isPressed)
            movement += Vector3.up;
        if (editorDraggedItem == null && (keyboard.fKey.isPressed || keyboard.leftCtrlKey.isPressed))
            movement -= Vector3.up;

        if (movement.sqrMagnitude > 1f)
            movement.Normalize();

        cameraTransform.position += movement * editorCameraMoveSpeed * Time.unscaledDeltaTime;
    }

    void TryStartEditorDrag(Mouse mouse)
    {
        Ray ray = gameCamera.ScreenPointToRay(mouse.position.ReadValue());
        RaycastHit[] hits = Physics.RaycastAll(ray, editorDragDistance, Physics.DefaultRaycastLayers,
            QueryTriggerInteraction.Ignore);
        List<PuzzleItem> currentItems = GetCurrentPuzzleItems();
        float closestHit = float.MaxValue;

        foreach (RaycastHit hit in hits)
        {
            if (hit.distance >= closestHit)
                continue;

            foreach (PuzzleItem item in currentItems)
            {
                if (hit.collider.transform != item.transform || item.isPlaced || item.grabInteractable.isSelected)
                    continue;

                editorDraggedItem = item;
                closestHit = hit.distance;
                break;
            }
        }

        if (editorDraggedItem == null)
            return;

        editorDraggedItem.hasBeenGrabbed = true;
        editorDraggedItem.body.isKinematic = true;
        editorDragStartDistance = Vector3.Dot(
            editorDraggedItem.transform.position - cameraTransform.position, cameraTransform.forward);
        editorDragPlane = new Plane(
            cameraTransform.forward,
            cameraTransform.position + cameraTransform.forward * editorDragStartDistance);
        if (editorDragPlane.Raycast(ray, out float distance))
            editorDragOffset = editorDraggedItem.transform.position - ray.GetPoint(distance);
        else
            editorDragOffset = Vector3.zero;
        editorDragVerticalOffset = Vector3.zero;
        editorDragDepthOffset = 0f;
    }

    List<PuzzleItem> GetCurrentPuzzleItems()
    {
        if (currentPuzzle == 1)
            return keys;
        if (currentPuzzle == 2)
            return artifactPieces;
        if (currentPuzzle == 3)
            return books;

        return new List<PuzzleItem>();
    }

    void ReleaseEditorDraggedItem()
    {
        if (editorDraggedItem == null)
            return;

        editorDraggedItem.body.linearVelocity = Vector3.zero;
        editorDraggedItem.body.angularVelocity = Vector3.zero;
        editorDraggedItem.body.isKinematic = false;
        editorDraggedItem = null;
    }

    void BuildInstructions()
    {
        // Create a world-space label for the puzzle directions.
        GameObject label = new GameObject("Puzzle Instructions");
        label.transform.SetParent(transform, false);
        label.transform.localPosition = new Vector3(0f, 0.42f, 0.15f);
        FaceTextToCamera(label.transform);
        instructionText = label.AddComponent<TextMesh>();
        instructionText.anchor = TextAnchor.MiddleCenter;
        instructionText.alignment = TextAlignment.Center;
        instructionText.fontSize = 36;
        instructionText.characterSize = 0.012f;
        instructionText.color = Color.white;

        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (font != null)
            instructionText.font = font;
    }

    void BuildKeysPuzzle()
    {
        // Place the keys around the play area and give each one a matching box.
        keyRoomRoot = CreateGroup("Key Puzzle Room", transform, Vector3.zero).gameObject;
        BuildRoomOutline(keyRoomRoot.transform, -1.8f, 1.8f, -1.2f, 3.2f);
        keyPuzzleObjectsRoot = CreateGroup("Key Puzzle Objects", transform, Vector3.zero).gameObject;
        Transform keyPuzzleObjects = keyPuzzleObjectsRoot.transform;
        Color brass = new Color(0.92f, 0.62f, 0.12f);
        PrimitiveType[] keyShapes = { PrimitiveType.Cube, PrimitiveType.Sphere, PrimitiveType.Cylinder };
        string[] shapeNames = { "Cube", "Sphere", "Cylinder" };
        float[] boxXPositions = { -0.48f, 0f, 0.48f };
        Vector3[] keyStarts =
        {
            new Vector3(-0.85f, -0.28f, 0.5f),
            new Vector3(0.72f, -0.38f, 0.35f),
            new Vector3(-0.05f, 0.02f, 1.28f)
        };
        Vector3[] keyTargets =
        {
            new Vector3(boxXPositions[0], -0.725f, 0.82f),
            new Vector3(boxXPositions[1], -0.725f, 0.82f),
            new Vector3(boxXPositions[2], -0.725f, 0.82f)
        };

        BuildKeyBoxes(keyShapes, shapeNames, boxXPositions, keyPuzzleObjects);
        for (int i = 0; i < keyStarts.Length; i++)
        {
            GameObject key = CreateItemRoot(shapeNames[i] + " Key", keyShapes[i], keyPuzzleObjects,
                keyStarts[i], new Vector3(0.12f, 0.12f, 0.12f), brass);
            CreateBlock("Key shaft", key.transform, new Vector3(0f, 0f, 0.11f),
                new Vector3(0.045f, 0.045f, 0.2f), brass, false);
            CreateBlock("Key tooth", key.transform, new Vector3(0.045f, 0f, 0.19f),
                new Vector3(0.08f, 0.045f, 0.055f), brass, false);
            keys.Add(CreatePuzzleItem(key, keyTargets[i], Quaternion.identity, brass));
        }

        keyDoor = BuildDoor("Key Door", keyRoomRoot.transform, false,
            new Vector3(0.35f, -0.55f, 2.8f), 1.4f, 1.7f);
    }

    void BuildKeyBoxes(PrimitiveType[] keyShapes, string[] shapeNames, float[] boxXPositions, Transform parent)
    {
        // Build one open box for each key shape.
        Transform boxes = CreateGroup("Key Shape Boxes", parent, new Vector3(0f, -0.82f, 0.82f));
        Color wood = new Color(0.34f, 0.18f, 0.08f);

        for (int i = 0; i < keyShapes.Length; i++)
        {
            Transform box = CreateGroup(shapeNames[i] + " Box", boxes, new Vector3(boxXPositions[i], 0f, 0f));
            CreateBlock("Box Base", box, Vector3.zero, new Vector3(0.42f, 0.07f, 0.36f), wood, false);
            CreateBlock("Box Left", box, new Vector3(-0.18f, 0.16f, 0f),
                new Vector3(0.06f, 0.3f, 0.36f), wood, false);
            CreateBlock("Box Right", box, new Vector3(0.18f, 0.16f, 0f),
                new Vector3(0.06f, 0.3f, 0.36f), wood, false);
            CreateBlock("Box Front", box, new Vector3(0f, 0.16f, -0.15f),
                new Vector3(0.3f, 0.3f, 0.06f), wood, false);
            CreateBlock("Box Back", box, new Vector3(0f, 0.16f, 0.15f),
                new Vector3(0.3f, 0.3f, 0.06f), wood, false);

            GameObject shapeMarker = GameObject.CreatePrimitive(keyShapes[i]);
            shapeMarker.name = "Matching Shape Marker";
            shapeMarker.transform.SetParent(box, false);
            shapeMarker.transform.localPosition = new Vector3(0f, 0.16f, -0.19f);
            shapeMarker.transform.localScale = new Vector3(0.13f, 0.13f, 0.06f);
            shapeMarker.GetComponent<Renderer>().sharedMaterial = GetMaterial(new Color(0.85f, 0.85f, 0.85f));
            shapeMarker.GetComponent<Collider>().enabled = false;

            CreateText(shapeNames[i] + " Box Label", box, new Vector3(0f, 0.38f, 0f),
                shapeNames[i].ToUpperInvariant(), 18, Color.white);
        }
    }

    void BuildArtifactPuzzle()
    {
        // Each shape has a marked spot; hide the puzzle until it is unlocked.
        artifactRoot = CreateGroup("Puzzle 2 - Broken Artifact", transform, Vector3.zero).gameObject;
        Transform board = CreateGroup("Artifact Board", artifactRoot.transform, new Vector3(0.7f, -0.23f, 1.95f));
        CreateBlock("Board backing", board, Vector3.zero, new Vector3(1.75f, 0.83f, 0.08f),
            new Color(0.16f, 0.2f, 0.25f), false);

        PrimitiveType[] shapes = { PrimitiveType.Cube, PrimitiveType.Sphere, PrimitiveType.Cylinder };
        Vector3[] targets =
        {
            new Vector3(0.13f, -0.23f, 1.88f),
            new Vector3(0.7f, -0.23f, 1.88f),
            new Vector3(1.27f, -0.23f, 1.88f)
        };
        Vector3[] starts =
        {
            new Vector3(-0.13f, -0.48f, 1.15f),
            new Vector3(0.53f, -0.48f, 1.35f),
            new Vector3(1.15f, -0.48f, 1.15f)
        };
        Vector3[] sizes =
        {
            new Vector3(0.25f, 0.25f, 0.18f),
            new Vector3(0.25f, 0.25f, 0.18f),
            new Vector3(0.19f, 0.28f, 0.19f)
        };
        Quaternion[] startRotations =
        {
            Quaternion.Euler(0f, 0f, 90f),
            Quaternion.Euler(0f, 0f, 90f),
            Quaternion.Euler(0f, 0f, 90f)
        };
        Color[] colors =
        {
            new Color(0.2f, 0.65f, 0.95f),
            new Color(0.95f, 0.42f, 0.16f),
            new Color(0.62f, 0.35f, 0.85f)
        };
        string[] names = { "Cube", "Sphere", "Cylinder" };

        for (int i = 0; i < shapes.Length; i++)
        {
            Vector3 slotPosition = new Vector3(targets[i].x - 0.7f, 0f, -0.035f);
            CreateSlotFrame(board, slotPosition, 0.43f, 0.42f);
            CreateBlock("Slot Rotation Mark", board, slotPosition + new Vector3(0f, 0.13f, -0.055f),
                new Vector3(0.2f, 0.025f, 0.015f), Color.white, false);
            CreateText("Slot Label", board, new Vector3(targets[i].x - 0.7f, -0.34f, -0.035f),
                names[i].ToUpperInvariant(), 22, Color.white);
            GameObject piece = CreateItemRoot(names[i] + " Artifact Piece", shapes[i], artifactRoot.transform,
                starts[i], sizes[i], colors[i]);
            piece.transform.localRotation = startRotations[i];
            CreateBlock("Piece Rotation Mark", piece.transform, new Vector3(0f, 0f, -0.52f),
                new Vector3(0.65f, 0.1f, 0.08f), Color.white, false);
            artifactPieces.Add(CreatePuzzleItem(piece, targets[i], Quaternion.identity, colors[i], true));
        }

        CreateText("Artifact Instructions", board, new Vector3(0f, 0.58f, -0.035f),
            "ROTATE THE WHITE STRIPES TO MATCH THE SLOT MARKS", 18, Color.white);
        artifactRoot.SetActive(false);
    }

    void BuildSecretPassage()
    {
        // Room one contains the bookshelf; room two stays hidden until the books are ordered.
        firstRoomRoot = CreateGroup("Secret Passage - Room 1", transform, Vector3.zero).gameObject;
        BuildRoomOutline(firstRoomRoot.transform, -1.8f, 1.8f, 0.55f, 2.6f);
        BuildBookshelf();
        artifactDoor = BuildDoor("Artifact Door", firstRoomRoot.transform, false,
            new Vector3(-0.85f, -0.55f, 0.55f), 1.4f, 1.7f);
        passageDoor = BuildDoor("Passage Door", firstRoomRoot.transform, false,
            new Vector3(-0.85f, -0.55f, 2.6f), 1.2f, 1.7f);
        firstRoomRoot.SetActive(false);

        secondRoomRoot = CreateGroup("Secret Passage - Room 2", transform, Vector3.zero).gameObject;
        BuildRoomOutline(secondRoomRoot.transform, -1.8f, 1.8f, 2.6f, 4.6f);
        BuildFinalButton();
        secondRoomRoot.SetActive(false);
    }

    void BuildRoomOutline(Transform parent, float minX, float maxX, float minZ, float maxZ)
    {
        // Open frames define the rooms without blocking the real-world view.
        Color outline = new Color(0.28f, 0.72f, 0.78f);
        float bottom = -1.8f;
        float top = 1.2f;
        float beam = 0.045f;
        float centerX = (minX + maxX) * 0.5f;
        float centerZ = (minZ + maxZ) * 0.5f;
        float width = maxX - minX;
        float depth = maxZ - minZ;

        foreach (float x in new[] { minX, maxX })
        {
            foreach (float z in new[] { minZ, maxZ })
                CreateBlock("Room Corner", parent, new Vector3(x, (top + bottom) * 0.5f, z),
                    new Vector3(beam, top - bottom, beam), outline, false);
        }

        foreach (float y in new[] { bottom, top })
        {
            CreateBlock("Room Frame", parent, new Vector3(centerX, y, minZ), new Vector3(width, beam, beam), outline, false);
            CreateBlock("Room Frame", parent, new Vector3(centerX, y, maxZ), new Vector3(width, beam, beam), outline, false);
            CreateBlock("Room Frame", parent, new Vector3(minX, y, centerZ), new Vector3(beam, beam, depth), outline, false);
            CreateBlock("Room Frame", parent, new Vector3(maxX, y, centerZ), new Vector3(beam, beam, depth), outline, false);
        }
    }

    void BuildBookshelf()
    {
        // Arrange the targets left to right in the order shown above the shelf.
        bookPuzzleRoot = CreateGroup("Bookshelf Puzzle Objects", firstRoomRoot.transform, Vector3.zero).gameObject;
        Transform puzzleObjects = bookPuzzleRoot.transform;
        Transform shelf = CreateGroup("Bookshelf", puzzleObjects, new Vector3(-0.9f, -0.72f, 1.68f));
        Color wood = new Color(0.36f, 0.2f, 0.1f);
        CreateBlock("Shelf", shelf, new Vector3(0f, -0.12f, 0f), new Vector3(1.15f, 0.08f, 0.28f), wood, false);
        CreateBlock("Shelf Left Support", shelf, new Vector3(-0.5f, -0.3f, 0f), new Vector3(0.07f, 0.58f, 0.24f), wood, false);
        CreateBlock("Shelf Right Support", shelf, new Vector3(0.5f, -0.3f, 0f), new Vector3(0.07f, 0.58f, 0.24f), wood, false);

        CreateText("Book Order", shelf, new Vector3(0f, 0.45f, 0f),
            "ORDER: RED  -  BLUE  -  YELLOW", 20, Color.white);
        Vector3[] targets =
        {
            new Vector3(-1.25f, -0.63f, 1.68f),
            new Vector3(-0.9f, -0.63f, 1.68f),
            new Vector3(-0.55f, -0.63f, 1.68f)
        };
        Vector3[] starts =
        {
            new Vector3(-0.55f, -0.63f, 1.25f),
            new Vector3(-1.25f, -0.63f, 1.25f),
            new Vector3(-0.9f, -0.63f, 1.25f)
        };
        Color[] colors = { Color.red, Color.blue, new Color(1f, 0.72f, 0.05f) };
        string[] names = { "Red Book", "Blue Book", "Yellow Book" };

        for (int i = 0; i < names.Length; i++)
        {
            CreateSlotFrame(puzzleObjects, targets[i], 0.2f, 0.42f);
            GameObject book = CreateItemRoot(names[i], PrimitiveType.Cube, puzzleObjects,
                starts[i], new Vector3(0.17f, 0.34f, 0.08f), colors[i]);
            CreateBlock("Book Spine", book.transform, new Vector3(-0.055f, 0f, -0.042f),
                new Vector3(0.025f, 0.32f, 0.012f), Color.white, false);
            books.Add(CreatePuzzleItem(book, targets[i], Quaternion.identity, colors[i]));
        }
    }

    void BuildFinalButton()
    {
        // Use head gaze in XR and the mouse pointer in the Unity Editor.
        finalButtonRoot = CreateGroup("Final Button Puzzle Objects", secondRoomRoot.transform, Vector3.zero).gameObject;
        GameObject button = GameObject.CreatePrimitive(PrimitiveType.Cube);
        button.name = "Final Gaze Button";
        button.transform.SetParent(finalButtonRoot.transform, false);
        button.transform.localPosition = new Vector3(-0.85f, -0.12f, 3.65f);
        button.transform.localScale = new Vector3(0.32f, 0.22f, 0.14f);
        button.GetComponent<Renderer>().sharedMaterial = GetMaterial(new Color(0.1f, 0.45f, 1f));
        finalButtonCollider = button.GetComponent<Collider>();
        CreateBlock("Button Pedestal", finalButtonRoot.transform,
            new Vector3(-0.85f, -0.65f, 3.65f), new Vector3(0.45f, 0.18f, 0.3f),
            new Color(0.2f, 0.22f, 0.25f), false);
        CreateText("Button Instruction", finalButtonRoot.transform,
            new Vector3(-0.85f, 0.2f, 3.65f), "LOOK HERE FOR 2 SECONDS", 22, Color.white);
    }

    Transform BuildDoor(string name, Transform parent, bool alongX, Vector3 center, float width, float height)
    {
        // The panel is offset from the hinge so rotating the pivot opens the doorway.
        Color frameColor = new Color(0.65f, 0.68f, 0.72f);
        float thickness = 0.07f;
        Transform pivot = CreateGroup(name + " Hinge", parent, center);

        if (alongX)
        {
            float firstZ = center.z - width * 0.5f;
            float secondZ = center.z + width * 0.5f;
            CreateBlock(name + " Frame", parent, new Vector3(center.x, center.y, firstZ),
                new Vector3(thickness, height, thickness), frameColor, false);
            CreateBlock(name + " Frame", parent, new Vector3(center.x, center.y, secondZ),
                new Vector3(thickness, height, thickness), frameColor, false);
            CreateBlock(name + " Frame", parent, new Vector3(center.x, center.y + height * 0.5f, center.z),
                new Vector3(thickness, thickness, width + thickness), frameColor, false);
            CreateBlock(name + " Panel", pivot, new Vector3(0f, 0f, width * 0.5f),
                new Vector3(thickness * 0.65f, height - 0.06f, width - 0.04f),
                new Color(0.38f, 0.43f, 0.5f), false);
        }
        else
        {
            float firstX = center.x - width * 0.5f;
            float secondX = center.x + width * 0.5f;
            CreateBlock(name + " Frame", parent, new Vector3(firstX, center.y, center.z),
                new Vector3(thickness, height, thickness), frameColor, false);
            CreateBlock(name + " Frame", parent, new Vector3(secondX, center.y, center.z),
                new Vector3(thickness, height, thickness), frameColor, false);
            CreateBlock(name + " Frame", parent, new Vector3(center.x, center.y + height * 0.5f, center.z),
                new Vector3(width + thickness, thickness, thickness), frameColor, false);
            CreateBlock(name + " Panel", pivot, new Vector3(width * 0.5f, 0f, 0f),
                new Vector3(width - 0.04f, height - 0.06f, thickness * 0.65f),
                new Color(0.38f, 0.43f, 0.5f), false);
        }

        return pivot;
    }

    void CreateSlotFrame(Transform parent, Vector3 center, float width, float height)
    {
        // Four thin blocks form an outline for an object to fit into.
        Color outline = new Color(0.78f, 0.82f, 0.86f);
        float thickness = 0.025f;
        CreateBlock("Slot Outline", parent, center + new Vector3(0f, height * 0.5f, 0f),
            new Vector3(width, thickness, thickness), outline, false);
        CreateBlock("Slot Outline", parent, center - new Vector3(0f, height * 0.5f, 0f),
            new Vector3(width, thickness, thickness), outline, false);
        CreateBlock("Slot Outline", parent, center + new Vector3(width * 0.5f, 0f, 0f),
            new Vector3(thickness, height, thickness), outline, false);
        CreateBlock("Slot Outline", parent, center - new Vector3(width * 0.5f, 0f, 0f),
            new Vector3(thickness, height, thickness), outline, false);
    }

    GameObject CreateItemRoot(string name, PrimitiveType shape, Transform parent, Vector3 position,
        Vector3 scale, Color color)
    {
        // XRI handles grabbing; the primitive supplies a collider and gets a Rigidbody.
        GameObject item = GameObject.CreatePrimitive(shape);
        item.name = name;
        item.transform.SetParent(parent, false);
        item.transform.localPosition = position;
        item.transform.localScale = scale;
        item.GetComponent<Renderer>().sharedMaterial = GetMaterial(color);
        Rigidbody body = item.AddComponent<Rigidbody>();
        body.useGravity = false;
        body.isKinematic = false;
        body.interpolation = RigidbodyInterpolation.Interpolate;
        body.collisionDetectionMode = CollisionDetectionMode.Continuous;
        XRGrabInteractable grab = item.AddComponent<XRGrabInteractable>();
        grab.throwOnDetach = false;
        return item;
    }

    PuzzleItem CreatePuzzleItem(GameObject gameObject, Vector3 targetPosition, Quaternion targetRotation,
        Color color, bool requiresRotation = false)
    {
        // Store the target and components for placement checks.
        return new PuzzleItem
        {
            transform = gameObject.transform,
            grabInteractable = gameObject.GetComponent<XRGrabInteractable>(),
            body = gameObject.GetComponent<Rigidbody>(),
            renderers = gameObject.GetComponentsInChildren<Renderer>(true),
            targetPosition = targetPosition,
            targetRotation = targetRotation,
            originalColor = color,
            requiresRotation = requiresRotation
        };
    }

    void UpdateItems(List<PuzzleItem> items)
    {
        // Count an item after it has been grabbed, released, and aligned with its target.
        foreach (PuzzleItem item in items)
        {
            if (item.isPlaced || item == editorDraggedItem)
                continue;

            if (item.grabInteractable.isSelected)
            {
                item.hasBeenGrabbed = true;
                continue;
            }

            bool nearTarget = Vector3.Distance(item.transform.localPosition, item.targetPosition) <= snapDistance;
            bool rotationMatches = !item.requiresRotation ||
                Quaternion.Angle(item.transform.localRotation, item.targetRotation) <= artifactRotationTolerance;

            if (item.hasBeenGrabbed && nearTarget && rotationMatches)
            {
                PlaceItem(item);
            }
        }
    }

    void PlaceItem(PuzzleItem item)
    {
        // Snap the item into place and turn it green.
        item.transform.localPosition = item.targetPosition;
        item.transform.localRotation = item.targetRotation;
        item.body.linearVelocity = Vector3.zero;
        item.body.angularVelocity = Vector3.zero;
        item.body.isKinematic = true;
        item.grabInteractable.enabled = false;
        item.isPlaced = true;

        foreach (Renderer renderer in item.renderers)
            renderer.sharedMaterial = GetMaterial(Color.green);
    }

    bool AllPlaced(List<PuzzleItem> items)
    {
        // Return true when every item in the current puzzle is placed.
        if (items.Count == 0)
            return false;

        foreach (PuzzleItem item in items)
        {
            if (!item.isPlaced)
                return false;
        }

        return true;
    }

    void CompleteKeysPuzzle()
    {
        // Finish the key puzzle, play its sound, and unlock the artifact.
        if (keysCompleted)
            return;

        keysCompleted = true;
        currentPuzzle = 2;
        PlayCompletionSound();
        SetInstruction("The key door is open. Assemble the artifact.");
        artifactRoot.SetActive(true);
        StartCoroutine(AnimateDoor(keyDoor, Quaternion.Euler(0f, 90f, 0f)));
        StartCoroutine(RemovePuzzleAfterFeedback(keyPuzzleObjectsRoot));
        StartCoroutine(RemovePuzzleAfterFeedback(keyRoomRoot));
    }

    void CompleteArtifactPuzzle()
    {
        // Reveal the bookshelf after all artifact pieces are placed.
        if (artifactCompleted)
            return;

        artifactCompleted = true;
        currentPuzzle = 3;
        PlayCompletionSound();
        SetInstruction("The artifact is whole. Arrange the books in order.");
        firstRoomRoot.SetActive(true);
        StartCoroutine(AnimateDoor(artifactDoor, Quaternion.Euler(0f, -90f, 0f)));
        StartCoroutine(RemovePuzzleAfterFeedback(artifactRoot));
        StartCoroutine(RemovePuzzleAfterFeedback(artifactDoor.gameObject));
    }

    void CompleteBooksPuzzle()
    {
        // Open the passage before showing the last room and button.
        if (booksCompleted)
            return;

        booksCompleted = true;
        currentPuzzle = 4;
        PlayCompletionSound();
        SetInstruction("The passage is open. Look at the blue button for two seconds.");
        StartCoroutine(OpenPassage());
        StartCoroutine(RemovePuzzleAfterFeedback(bookPuzzleRoot));
    }

    IEnumerator OpenPassage()
    {
        yield return AnimateDoor(passageDoor, Quaternion.Euler(0f, 90f, 0f));
        Destroy(passageDoor.gameObject);
        secondRoomRoot.SetActive(true);
        buttonReady = true;
    }

    IEnumerator RemovePuzzleAfterFeedback(GameObject puzzleObjects)
    {
        yield return new WaitForSeconds(Mathf.Max(0.1f, doorAnimationDuration));
        if (puzzleObjects != null)
            Destroy(puzzleObjects);
    }

    IEnumerator AnimateDoor(Transform door, Quaternion target)
    {
        // Rotate the door over a short period of time.
        Quaternion start = door.localRotation;
        float duration = Mathf.Max(0.1f, doorAnimationDuration);
        float elapsed = 0f;
        while (elapsed < duration)
        {
            elapsed += Time.deltaTime;
            door.localRotation = Quaternion.Slerp(start, target, Mathf.Clamp01(elapsed / duration));
            yield return null;
        }

        door.localRotation = target;
    }

    void UpdateFinalButtonGaze()
    {
        // Use the mouse pointer in the Unity Editor when no headset is active.
        Ray gaze = IsEditorMouseTesting() && Mouse.current != null
            ? gameCamera.ScreenPointToRay(Mouse.current.position.ReadValue())
            : new Ray(cameraTransform.position, cameraTransform.forward);
        RaycastHit[] hits = Physics.RaycastAll(gaze, 8f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
        bool lookingAtButton = false;
        foreach (RaycastHit hit in hits)
        {
            if (hit.collider == finalButtonCollider)
            {
                lookingAtButton = true;
                break;
            }
        }

        if (!lookingAtButton)
        {
            gazeTimer = 0f;
            SetInstruction("Look at the blue button for two seconds.");
            return;
        }

        gazeTimer += Time.deltaTime;
        if (gazeTimer >= gazeDwellSeconds)
        {
            gameCompleted = true;
            PlayCompletionSound();
            SetInstruction("Congratulations! All Puzzles Completed!");
            StartCoroutine(RemovePuzzleAfterFeedback(finalButtonRoot));
        }
        else
        {
            SetInstruction("Keep looking... " + (gazeDwellSeconds - gazeTimer).ToString("0.0") + "s");
        }
    }

    void SetInstruction(string message)
    {
        if (instructionText != null)
        {
            if (IsEditorMouseTesting())
                message += "\n\nUNITY TEST: WASD move; hold RIGHT MOUSE to look; R/F move camera vertically."
                    + "\nSPACE + LEFT MOUSE drag; I/K move depth, R/F height, Q/E rotate.";

            instructionText.text = message;
        }
    }

    void OnDisable()
    {
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
    }

    void PlayCompletionSound()
    {
        // Play the same short sound when a puzzle is finished.
        if (completionClip != null && audioSource != null)
            audioSource.PlayOneShot(completionClip, completionVolume);
    }

    AudioClip CreateCompletionClip()
    {
        // Generate a short two-note beep without an audio asset.
        const int sampleRate = 22050;
        const int sampleCount = 6615;
        AudioClip clip = AudioClip.Create("Puzzle Complete", sampleCount, 1, sampleRate, false);
        float[] samples = new float[sampleCount];
        for (int i = 0; i < sampleCount; i++)
        {
            float time = (float)i / sampleRate;
            float envelope = 1f - (float)i / sampleCount;
            float frequency = time < 0.1f ? 660f : 880f;
            samples[i] = Mathf.Sin(2f * Mathf.PI * frequency * time) * envelope * 0.25f;
        }
        clip.SetData(samples, 0);
        return clip;
    }

    Transform CreateGroup(string name, Transform parent, Vector3 localPosition)
    {
        // Use empty parent objects to organize generated scene objects.
        GameObject group = new GameObject(name);
        Transform result = group.transform;
        result.SetParent(parent, false);
        result.localPosition = localPosition;
        return result;
    }

    void CreateBlock(string name, Transform parent, Vector3 localPosition, Vector3 size, Color color, bool hasCollider)
    {
        // Disable colliders on scenery blocks that do not need them.
        GameObject block = GameObject.CreatePrimitive(PrimitiveType.Cube);
        block.name = name;
        block.transform.SetParent(parent, false);
        block.transform.localPosition = localPosition;
        block.transform.localScale = size;
        block.GetComponent<Renderer>().sharedMaterial = GetMaterial(color);
        Collider blockCollider = block.GetComponent<Collider>();
        if (!hasCollider)
            blockCollider.enabled = false;
    }

    void CreateText(string name, Transform parent, Vector3 localPosition, string message, int fontSize, Color color)
    {
        // Create labels with consistent text settings.
        GameObject label = new GameObject(name);
        label.transform.SetParent(parent, false);
        label.transform.localPosition = localPosition;
        FaceTextToCamera(label.transform);
        TextMesh text = label.AddComponent<TextMesh>();
        text.text = message;
        text.anchor = TextAnchor.MiddleCenter;
        text.alignment = TextAlignment.Center;
        text.fontSize = fontSize;
        text.characterSize = 0.01f;
        text.color = color;

        Font font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (font != null)
            text.font = font;
    }

    void FaceTextToCamera(Transform textTransform)
    {
        Vector3 direction = textTransform.position - cameraTransform.position;
        if (direction.sqrMagnitude > 0.001f)
            textTransform.rotation = Quaternion.LookRotation(direction, Vector3.up);
    }

    Material GetMaterial(Color color)
    {
        // Reuse materials by color instead of creating one for every block.
        if (materials.TryGetValue(color, out Material material))
            return material;

        Shader shader = Shader.Find("Universal Render Pipeline/Lit");
        if (shader == null)
            shader = Shader.Find("Standard");

        if (shader == null)
        {
            Debug.LogError("PuzzleMain could not find a supported material shader.");
            return null;
        }

        material = new Material(shader);
        material.color = color;
        materials.Add(color, material);
        return material;
    }
}