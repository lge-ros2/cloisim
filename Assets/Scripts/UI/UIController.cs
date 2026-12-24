/*
 * Copyright (c) 2024 LG Electronics Inc.
 *
 * SPDX-License-Identifier: MIT
 */

using System.Collections.Concurrent;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

public class UIController : MonoBehaviour
{
	private static int _mainThreadId;

	public enum CameraViewModeEnum
	{
		Perspective,
		Orthographic
	}

	private UIDocument _uiDocument = null;
	private VisualElement _rootVisualElement = null;
	public VisualElement RootVisualElement => _rootVisualElement;
	private Toggle _toggleLockVerticalMoving = null;
	private TextField _scaleField = null;
	private Label _statusMessage = null;
	private string _lastStatusText = string.Empty;
	private Color _lastStatusColor = Color.clear;
	private VisualElement _loadingOverlay = null;
	private VisualElement _worldSplash;
	private Label _splashDetail;
	private bool _showingSplash;
	private static bool _splashShown;
	private Label _loadingTitle = null;
	private Label _loadingDetail = null;
	private string _loadingTitleBase = string.Empty;
	private const float LoadingDotPeriod = 0.4f;
	private CameraKeyOverlay _cameraKeyOverlay = null;
	private Button _buttonCameraView = null;
	private Button _buttonHelp = null;
	private Button _buttonWorldSelect = null;
	private bool _worldSelectButtonVisible = false;
	private Button _recordSave = null;
	private Button _buttonImport = null;
	private Button _buttonPropsBox = null;
	private Button _buttonPropsCylinder = null;
	private Button _buttonPropsSphere = null;
	private readonly ConcurrentQueue<StatusMessageRequest> _pendingStatusMessages = new();

	private const float CameraViewDistance = 30f;
	private const float ScaleFactorMin = 0.01f;
	private const float ScaleFactorMax = 10;
	private string _prevScaleFactorString = string.Empty;

	private readonly struct StatusMessageRequest
	{
		public string Message { get; }
		public Color Color { get; }

		public StatusMessageRequest(string message, Color color)
		{
			Message = message;
			Color = color;
		}
	}

	void Awake()
	{
		_mainThreadId = System.Threading.Thread.CurrentThread.ManagedThreadId;
		_uiDocument = GetComponent<UIDocument>();
		_rootVisualElement = _uiDocument.rootVisualElement;
		_cameraKeyOverlay = new CameraKeyOverlay(_rootVisualElement);
		_loadingOverlay = _rootVisualElement.Q("LoadingOverlay");
		_loadingTitle = _rootVisualElement.Q<Label>("LoadingTitle");
		_loadingDetail = _rootVisualElement.Q<Label>("LoadingDetail");
		_worldSplash = _rootVisualElement.Q("WorldSplash");
		_splashDetail = _worldSplash.Q<Label>("SplashDetail");
		HideLoadingOverlay();
	}

	// Start is called before the first frame update
	void Start()
	{
		var objectSpawning = Main.ObjectSpawning;
		var core = Main.Core;

		_toggleLockVerticalMoving = _rootVisualElement.Q<Toggle>("LockVerticalMoving");
		_toggleLockVerticalMoving.RegisterValueChangedCallback(x => Main.CameraControl.VerticalMovementLock = x.newValue);

		_buttonCameraView = _rootVisualElement.Q<Button>("CameraView");
		_buttonCameraView.clickable.clicked += () => ShowCameraView();

		_scaleField = _rootVisualElement.Q<TextField>("ScaleField");
		var scaleFieldTextElem = _scaleField.Q<TextElement>();
		scaleFieldTextElem.style.unityTextAlign = TextAnchor.MiddleCenter;

		if (float.TryParse(_scaleField.text, out var scaleFactor))
		{
			objectSpawning.SetScaleFactor(scaleFactor);
		}
		_scaleField.RegisterCallback<FocusOutEvent>(OnFocusOutScaleField);
		_prevScaleFactorString = _scaleField.text;

		_buttonPropsBox = _rootVisualElement.Q<Button>("PropsBox");
		_buttonPropsCylinder = _rootVisualElement.Q<Button>("PropsCylinder");
		_buttonPropsSphere = _rootVisualElement.Q<Button>("PropsSphere");

		_buttonPropsBox.clickable.clicked += () => SelectPropButton(_buttonPropsBox, ObjectSpawning.PropsType.BOX);
		_buttonPropsCylinder.clickable.clicked += () => SelectPropButton(_buttonPropsCylinder, ObjectSpawning.PropsType.CYLINDER);
		_buttonPropsSphere.clickable.clicked += () => SelectPropButton(_buttonPropsSphere, ObjectSpawning.PropsType.SPHERE);

		// Re-apply any message set before this Start() (e.g. from Main.Awake) instead of wiping it.
		_statusMessage = _rootVisualElement.Q<Label>("StatusMessage");
		ApplyStatusMessage(_lastStatusText, _lastStatusColor);

		_buttonHelp = _rootVisualElement.Q<Button>("Help");
		_buttonHelp.clickable.clicked += () => ShowHelp();

		_buttonWorldSelect = _rootVisualElement.Q<Button>("WorldSelect");
		_buttonWorldSelect.clickable.clicked += () => Main.WorldImporter.ShowWorldList(true);
		SetWorldSelectButtonVisible(_worldSelectButtonVisible);

		_recordSave = _rootVisualElement.Q<Button>("Record");
		_recordSave.clickable.clicked += () => {

			var recording = Main.Instance.ToggleRecord();
			OnRecordClicked(recording);
		};

		var buttonSave = _rootVisualElement.Q<Button>("Save");
		buttonSave.clickable.clicked += () => Main.Instance.SaveWorld();

		_buttonImport = _rootVisualElement.Q<Button>("Import");
		_buttonImport.clickable.clicked += () => {
			_buttonImport.ToggleInClassList("selected");
			Main.ModelImporter.ToggleModelList();
		};

		var buttonHome = _rootVisualElement.Q<Button>("Home");
 		buttonHome.clickable.clicked += () => Main.CameraControl.StartCameraChange(Main.CameraInitPose);
		buttonHome.RegisterCallback<MouseEnterEvent>(delegate { ChangeBackground(ref buttonHome, Color.gray); });
		buttonHome.RegisterCallback<MouseLeaveEvent>(delegate { ChangeBackground(ref buttonHome, Color.clear); });

		BindCameraViewButton(_rootVisualElement.Q<Button>("Front"), Vector3.forward, core);
		BindCameraViewButton(_rootVisualElement.Q<Button>("Left"), Vector3.right, core);
		BindCameraViewButton(_rootVisualElement.Q<Button>("Back"), Vector3.back, core);
		BindCameraViewButton(_rootVisualElement.Q<Button>("Right"), Vector3.left, core);
		BindCameraViewButton(_rootVisualElement.Q<Button>("Top"), Vector3.up, core);
		BindCameraViewButton(_rootVisualElement.Q<Button>("Bottom"), Vector3.down, core);

		var camViewEnumField = _rootVisualElement.Q<EnumField>("CameraViewModeEnum");
		var enumFieldTextElem = camViewEnumField.Q<TextElement>();
		enumFieldTextElem.style.marginRight = 0;
		camViewEnumField.Init(CameraViewModeEnum.Perspective);
		camViewEnumField.SetEnabled(true);
		camViewEnumField.RegisterValueChangedCallback(evt =>
		{
			if (!evt.previousValue.Equals(evt.newValue))
			{
				// Debug.Log("Change Camera view mode: " + evt.newValue);
				if (evt.newValue.Equals(CameraViewModeEnum.Perspective))
				{
					Main.SetCameraPerspective();
				}
				else
				{
					Main.SetCameraOrthographic();
				}
			}
		});

		UpdateWebServiceInfo();
		UpdateVersionInfo();
	}

	private void Update()
	{
		FlushPendingStatusMessages();
		AnimateLoadingTitle();
	}

	private void AnimateLoadingTitle()
	{
		if (_loadingTitle == null || _loadingOverlay == null || _loadingOverlay.style.display == DisplayStyle.None)
		{
			return;
		}

		var dotCount = (int)(Time.unscaledTime / LoadingDotPeriod) % 3 + 1;
		_loadingTitle.text = _loadingTitleBase + new string('.', dotCount);
	}

	private void FlushPendingStatusMessages()
	{
		while (_pendingStatusMessages.TryDequeue(out var request))
		{
			ApplyStatusMessage(request.Message, request.Color);
		}
	}

	private void ApplyStatusMessage(in string message, in Color color)
	{
		_lastStatusText = message;
		_lastStatusColor = color;

		if (_statusMessage != null)
		{
			_statusMessage.style.color = color;
			_statusMessage.text = message;
		}
	}

	private static bool IsMainThread()
	{
		return System.Threading.Thread.CurrentThread.ManagedThreadId == _mainThreadId;
	}

	private void ChangeBackground(ref Button button, in Color color)
	{
		button.style.backgroundColor = new StyleColor(color);
	}

	// Wires a camera-view button that positions the camera along the given world
	// direction at CameraViewDistance, looking at the target, with hover tint.
	private void BindCameraViewButton(Button button, Vector3 direction, GameObject lookTarget)
	{
		button.clickable.clicked += () =>
		{
			var position = direction * CameraViewDistance;
			var rotation = Quaternion.LookRotation(lookTarget.transform.position - position);
			Main.CameraControl.StartCameraChange(new Pose(position, rotation));
		};
		button.RegisterCallback<MouseEnterEvent>(delegate { ChangeBackground(ref button, Color.gray); });
		button.RegisterCallback<MouseLeaveEvent>(delegate { ChangeBackground(ref button, Color.clear); });
	}

	private void SelectPropButton(Button selected, ObjectSpawning.PropsType type)
	{
		var buttons = new List<Button>
		{
			_buttonPropsBox,
			_buttonPropsCylinder,
			_buttonPropsSphere
		};

		var currentPropType = Main.ObjectSpawning?.GetPropType();
		var finalPropType = (currentPropType == type) ? ObjectSpawning.PropsType.NONE : type;
		// Debug.Log(finalPropType);
		Main.ObjectSpawning?.SetPropType(finalPropType);

		foreach (var button in buttons)
		{
			button.RemoveFromClassList("selected");
		}

		if (finalPropType != ObjectSpawning.PropsType.NONE)
		{
			selected.AddToClassList("selected");
		}
	}

	void LateUpdate()
	{
		if (Keyboard.current[Key.F1].wasReleasedThisFrame)
		{
			ShowHelp();
		}
		else if (Keyboard.current[Key.F3].wasReleasedThisFrame)
		{
			_buttonImport.ToggleInClassList("selected");
			Main.ModelImporter.ToggleModelList();
		}
		else if (Keyboard.current[Key.Escape].wasReleasedThisFrame)
		{
			ShowHelp(false);
			ShowCameraView(false);
			_buttonImport.EnableInClassList("selected", false);
			Main.ModelImporter.ShowModelList(false);
		}
		else if (Keyboard.current[Key.LeftCtrl].isPressed)
		{
			if (Keyboard.current[Key.S].wasReleasedThisFrame)
			{
				// Debug.Log("Save World");
				Main.Instance.SaveWorld();
			}
		}
		else if (Keyboard.current[Key.Digit1].wasReleasedThisFrame)
		{
			if (!IsScaleFieldFocused())
			{
				SelectPropButton(_buttonPropsBox, ObjectSpawning.PropsType.BOX);
			}
		}
		else if (Keyboard.current[Key.Digit2].wasReleasedThisFrame)
		{
			if (!IsScaleFieldFocused())
			{
				SelectPropButton(_buttonPropsCylinder, ObjectSpawning.PropsType.CYLINDER);
			}
		}
		else if (Keyboard.current[Key.Digit3].wasReleasedThisFrame)
		{
			if (!IsScaleFieldFocused())
			{
				SelectPropButton(_buttonPropsSphere, ObjectSpawning.PropsType.SPHERE);
			}
		}
	}

	public void OnRecordClicked(bool enable)
	{
		_recordSave?.EnableInClassList("recording", enable);
	}

	public void ChangeCameraViewMode(in CameraViewModeEnum value)
	{
		var camViewEnumField = _rootVisualElement.Q<EnumField>("CameraViewModeEnum");
		camViewEnumField.SetValueWithoutNotify(value);
	}

	private void UpdateWebServiceInfo()
	{
		var label = _rootVisualElement.Q<Label>("WebServiceInfo");
		label.text = Main.SimulationService.ServicePort.ToString();
	}

	private void UpdateVersionInfo()
	{
		var label = _rootVisualElement.Q<Label>("VersionInfo");
		label.text = Application.version;
	}

	public bool IsScaleFieldFocused()
	{
		// Debug.Log(_scaleField?.panel.focusController.focusedElement);
		return _scaleField?.panel.focusController.focusedElement == _scaleField;
	}

	public void SetVerticalMovementLockToggle(in bool value)
	{
		_toggleLockVerticalMoving.value = value;
	}

	public void UpdateCameraKeyOverlay(CameraKeyOverlayInput activeInputs)
	{
		_cameraKeyOverlay?.Update(activeInputs);
	}

	public void SetWorldSelectButtonVisible(in bool visible)
	{
		_worldSelectButtonVisible = visible;
		if (_buttonWorldSelect != null)
		{
			_buttonWorldSelect.style.display = visible ? DisplayStyle.Flex : DisplayStyle.None;
		}
	}

	private void ShowHelp(in bool open = true)
	{
		var helpDialogScrollView = _rootVisualElement.Q<ScrollView>("HelpDialog");

		if (!open || helpDialogScrollView.style.display == DisplayStyle.Flex)
		{
			_buttonHelp?.EnableInClassList("selected", false);
			helpDialogScrollView.style.display = DisplayStyle.None;
			Main.CameraControl.BlockMouseWheelControl(false);
		}
		else
		{
			_buttonHelp?.EnableInClassList("selected", true);
			helpDialogScrollView.style.display = DisplayStyle.Flex;
			Main.CameraControl.BlockMouseWheelControl(true);
		}
	}

	private void ShowCameraView(in bool open = true)
	{
		var cameraViewMenuVisElem = _rootVisualElement.Q<VisualElement>("CameraViewMenu");
		var isVisible = cameraViewMenuVisElem.style.visibility == Visibility.Visible;
		cameraViewMenuVisElem.style.visibility = (!open || isVisible)? Visibility.Hidden : Visibility.Visible;
		_buttonCameraView?.EnableInClassList("selected", cameraViewMenuVisElem.style.visibility == Visibility.Visible);
	}

	private void OnFocusOutScaleField(FocusOutEvent evt)
	{
		var scaleFactorString = _scaleField.text;

		if (string.IsNullOrEmpty(scaleFactorString))
		{
			scaleFactorString = _prevScaleFactorString;
		}

		if (float.TryParse(scaleFactorString, out float scaleFactor))
		{
			if (scaleFactor < ScaleFactorMin)
			{
				_prevScaleFactorString = ScaleFactorMin.ToString();
				_scaleField.value = _prevScaleFactorString;
				scaleFactor = ScaleFactorMin;
			}
			else if (scaleFactor > ScaleFactorMax)
			{
				_prevScaleFactorString = ScaleFactorMax.ToString();
				_scaleField.value = _prevScaleFactorString;
				scaleFactor = ScaleFactorMax;
			}
			else
			{
				_prevScaleFactorString = scaleFactor.ToString();
			}
		}
		else
		{
			scaleFactor = float.Parse(_prevScaleFactorString);
			_scaleField.value = _prevScaleFactorString;
			Debug.Log("Invalid scale factor: " + scaleFactorString);
		}

		Main.ObjectSpawning?.SetScaleFactor(scaleFactor);
	}

	public void ClearMessage()
	{
		SetStatusMessage(string.Empty, Color.clear);
	}

	public void SetStatusMessage(in string message, in Color color)
	{
		if (!IsMainThread())
		{
			_pendingStatusMessages.Enqueue(new StatusMessageRequest(message, color));
			return;
		}

		ApplyStatusMessage(message, color);
	}

	[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
	private static void ResetSplash()
	{
		_splashShown = false;
	}

	public void ShowWorldLoading(string detail)
	{
		if (_splashShown)
		{
			ShowLoadingOverlay("Loading world...", detail);
			return;
		}

		_splashShown = true;
		var backend = Physics.GetCurrentIntegrationInfo();
		_worldSplash.Q<Label>("SplashVersion").text =
			$"{(backend.isFallback ? "Fallback" : backend.name)}   /   v{Application.version}";
		_splashDetail.text = detail;
		_showingSplash = true;
		_worldSplash.style.display = DisplayStyle.Flex;
		_worldSplash.schedule.Execute(() => _worldSplash.AddToClassList("show-surface")).StartingIn(350);
	}

	public void ShowLoadingOverlay(in string title, in string detail)
	{
		if (_loadingOverlay == null)
		{
			return;
		}

		_loadingTitleBase = title.TrimEnd('.');
		if (_loadingTitle != null)
		{
			_loadingTitle.text = _loadingTitleBase + "...";
		}

		UpdateLoadingOverlay(detail);
		_loadingOverlay.style.display = DisplayStyle.Flex;
	}

	public void UpdateLoadingOverlay(in string detail)
	{
		if (_showingSplash)
		{
			_worldSplash.AddToClassList("importing");
			_splashDetail.text = detail;
			return;
		}
		if (_loadingDetail != null)
		{
			_loadingDetail.text = detail;
		}
	}

	public void ShowPluginProgress(string detail)
	{
		if (_showingSplash)
			_worldSplash.AddToClassList("starting-plugins");
		UpdateLoadingOverlay(detail);
	}

	public void HideLoadingOverlay()
	{
		if (_showingSplash)
		{
			_showingSplash = false;
			_worldSplash.AddToClassList("finished");
			_worldSplash.schedule.Execute(() => _worldSplash.style.display = DisplayStyle.None).StartingIn(230);
		}
		if (_loadingOverlay != null)
		{
			_loadingOverlay.style.display = DisplayStyle.None;
		}
	}

	public void SetEventMessage(in string value)
	{
		ClearMessage();
		SetStatusMessage(value, Color.cyan);
	}

	public void SetDebugMessage(in string value)
	{
		ClearMessage();
		SetStatusMessage(value, Color.green);
	}

	public void SetInfoMessage(in string value)
	{
		ClearMessage();
		SetStatusMessage(value, Color.blue);
	}

	public void SetErrorMessage(in string value)
	{
		ClearMessage();
		SetStatusMessage(value, Color.red);
	}

	public void SetWarningMessage(in string value)
	{
		ClearMessage();
		SetStatusMessage(value, Color.yellow);
	}
}
