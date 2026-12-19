using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.UIElements;
using System.Collections.Generic;
using UnityEngine.InputSystem;

[RequireComponent(typeof(UIDocument))]
public class UIToolkitProcessor : MonoBehaviour
{
    [Tooltip("The persistent RenderTexture from your UniversalBlurFeature.")]
    [SerializeField] private RenderTexture sourceBlurTexture;

    [Tooltip("The USS class name of the VisualElements to apply the blur to.")]
    [SerializeField] private string translucentButtonClass = "translucent-element";

    [Tooltip("Foreground color overlaid on the blurred background.")]
    [SerializeField] private Color foregroundColor = new(1f, 1f, 1f, 0.3f);

    [Tooltip("Foreground color for the selected button.")]
    [SerializeField] private Color activeForegroundColor = new(0.7f, 1f, 0.7f, 0.5f);

    [SerializeField] private ScriptableVariables scriptableVariables;

    [SerializeField] private UIDocument uiDocument;

    private class BlurElement
    {
        public VisualElement element;
        public RenderTexture croppedRT;
        public Material material;
    }

    private readonly List<BlurElement> m_BlurElements = new();
    private Camera m_Camera;
    private CommandBuffer m_CommandBuffer;
    private static readonly int CropViewportRect = Shader.PropertyToID("_CropViewportRect");
    private static readonly int MainTex = Shader.PropertyToID("_MainTex");
    private static readonly int ForegroundColor = Shader.PropertyToID("_ForegroundColor");
    private TimeControl timeControl;
    /// <summary>The time panel's controller; null before Start.</summary>
    public TimeControl TimeControl => timeControl;
    private TimeControlView timeView;
    private DriveView driveView;
    private ContractView contractView;
    private PartsView partsView;
    private GarageView garageView;
    private InputAction pauseAction, fasterAction, slowerAction, partsAction;

    [Tooltip("Custom fast-forward ceiling at start, simulated seconds per real second.")]
    [SerializeField] private float startCustomRate = 10;

    void Start()
    {
        var root = uiDocument.rootVisualElement;
        SimulationLoop loop = SimulationLoop.Instance;
        // Without the loop (older test scenes) the clock below only feeds the fallback speed.
        GameClock clock = loop != null ? loop.Clock : new GameClock(Time.fixedDeltaTime);
        timeControl = new TimeControl(clock, startCustomRate);
        timeView = new TimeControlView(root, timeControl);
        driveView = new DriveView(root);
        contractView = new ContractView(root);
        partsView = new PartsView(root);
        garageView = new GarageView(root);

        pauseAction = new InputAction("TogglePause", binding: "<Keyboard>/space");
        fasterAction = new InputAction("Faster", binding: "<Keyboard>/period");
        slowerAction = new InputAction("Slower", binding: "<Keyboard>/comma");
        partsAction = new InputAction("Parts", binding: "<Keyboard>/p");
        partsAction.performed += _ => partsView.Shown = !partsView.Shown;
        partsAction.Enable();
        pauseAction.performed += _ => timeControl.TogglePause();
        fasterAction.performed += _ => timeControl.Faster();
        slowerAction.performed += _ => timeControl.Slower();
        pauseAction.Enable();
        fasterAction.Enable();
        slowerAction.Enable();
    }

    void Update()
    {
        if (timeControl == null)
            return;
        SimulationLoop loop = SimulationLoop.Instance;
        timeControl.Update(Time.unscaledDeltaTime, loop != null ? loop.ActualRate : timeControl.RequestedRate,
            loop != null && loop.HeldLastFrame);
        scriptableVariables.currentTimeSpeed = (float)timeControl.RequestedRate;
        timeView.Refresh(scriptableVariables.isUIMode);
        DriveStation station = PlayerDriver.Instance != null ? PlayerDriver.Instance.Station : null;
        driveView.Refresh(station);
        DeliveryContract contract = ContractBoard.Instance != null && ContractBoard.Instance.Ready ? ContractBoard.Instance.Current : null;
        Camera view = Camera.main;
        contractView.Refresh(contract, contract != null ? contract.company : null, station, view != null ? view.transform : null);
        partsView.Refresh(PartTrade.Instance, scriptableVariables.isUIMode);
        garageView.Refresh(Garage.Instance);
    }

    void OnDestroy()
    {
        timeView?.Dispose();
        timeControl?.Dispose();
        pauseAction?.Dispose();
        fasterAction?.Dispose();
        slowerAction?.Dispose();
        partsAction?.Dispose();
    }

    void OnEnable()
    {
        m_Camera = Camera.main;
        m_CommandBuffer = new CommandBuffer { name = "UIToolkit Blur Crop" };
        var elements = uiDocument.rootVisualElement.Query(className: translucentButtonClass).ToList();

        foreach (var element in elements)
        {
            var blurElement = new BlurElement
            {
                element = element,
                material = new Material(Shader.Find("Hidden/UI Toolkit Crop")),
            };
            m_BlurElements.Add(blurElement);
            element.RegisterCallback<GeometryChangedEvent>(evt => OnElementGeometryChanged(blurElement));
        }
    }

    private void OnDisable()
    {
        foreach (var blurElement in m_BlurElements)
        {
            if (blurElement.croppedRT != null)
            {
                blurElement.croppedRT.Release();
                DestroyImmediate(blurElement.croppedRT);
            }

            if (blurElement.material != null)
                DestroyImmediate(blurElement.material);

            if (blurElement.element != null)
                blurElement.element.style.backgroundImage = null;
        }

        m_BlurElements.Clear();
        m_CommandBuffer?.Release();
    }

    private void OnElementGeometryChanged(BlurElement blurElement)
    {
        int width = Mathf.CeilToInt(blurElement.element.resolvedStyle.width);
        int height = Mathf.CeilToInt(blurElement.element.resolvedStyle.height);

        if (width <= 0 || height <= 0)
            return;

        if (blurElement.croppedRT == null || blurElement.croppedRT.width != width || blurElement.croppedRT.height != height)
        {
            if (blurElement.croppedRT != null)
                blurElement.croppedRT.Release();

            blurElement.croppedRT = new RenderTexture(width, height, 0, sourceBlurTexture.format);
            blurElement.croppedRT.Create();
            blurElement.element.style.backgroundImage = new StyleBackground(Background.FromRenderTexture(blurElement.croppedRT));
        }
    }

    void LateUpdate()
    {
        if (sourceBlurTexture == null || m_Camera == null || m_CommandBuffer == null)
            return;

        m_CommandBuffer.Clear();

        foreach (var blurElement in m_BlurElements)
        {
            if (blurElement.croppedRT == null || blurElement.element == null || blurElement.material == null)
                continue;
            VisualElement element = blurElement.element;
            if (element.resolvedStyle.display == DisplayStyle.None || element.panel == null)
                continue;

            Rect bounds = blurElement.element.worldBound;
            float normalizedX = bounds.xMin / Screen.width;
            float normalizedY = bounds.yMin / Screen.height;
            float normalizedWidth = bounds.width / Screen.width;
            float normalizedHeight = bounds.height / Screen.height;

            var viewportRect = new Vector4(
                normalizedX,
                normalizedY,
                normalizedWidth,
                normalizedHeight
            );

            blurElement.material.SetVector(CropViewportRect, viewportRect);
            blurElement.material.SetTexture(MainTex, sourceBlurTexture);
            blurElement.material.SetColor(ForegroundColor,
                element.ClassListContains("active") ? activeForegroundColor : foregroundColor);

            m_CommandBuffer.SetRenderTarget(blurElement.croppedRT);
            m_CommandBuffer.SetViewport(new Rect(0, 0, blurElement.croppedRT.width, blurElement.croppedRT.height));
            m_CommandBuffer.DrawProcedural(Matrix4x4.identity, blurElement.material, 0, MeshTopology.Triangles, 3);
        }

        Graphics.ExecuteCommandBuffer(m_CommandBuffer);
    }

}