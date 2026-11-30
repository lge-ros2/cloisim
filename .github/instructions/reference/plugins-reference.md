# Plugin Reference

Detail moved out of `plugins.instructions.md`. Read when a task touches plugin lifecycle, threads, or service requests.

## Lifecycle

```
Awake() → SetCustomHandleRequestMessage() → OnAwake() [abstract]
Start() → OnPluginLoad() [virtual] → resolve names → DelayedOnStart() coroutine
DelayedOnStart() → OnStart() [abstract coroutine] → _thread.Start() → IsStarted = true → Started event
Reset() → OnReset() [virtual]
OnDestroy() → _thread.Dispose() → join threads → _transport.Dispose() → DeregisterDevice()
```

Startup is staggered: each plugin yields `_globalSequence` frames before `OnStart()` so ports are not registered simultaneously.

## Transport Details

- The `key` argument (`"Data"`, `"Info"`, `"Rx"`, …) becomes part of the hash key: `modelName + partsName + subPartsName + key`
- All sockets **bind** on `tcp://*:{port}`; the external bridge connects
- Every message frame is prefixed with an 8-byte hash tag for routing

## Thread Functions

| Function | Behavior |
|----------|----------|
| `SenderThread` | Gets `Publisher`, drains the device's `DeviceMessageQueue`, publishes each message |
| `ReceiverThread` | Gets `Subscriber`, receives messages, pushes them to the device queue |
| `ServiceThread` | Gets `Responsor`, receives requests, dispatches to handler delegates |

The device passed to `AddThread()` is available as `paramObject.param` inside the thread function.

## Service Requests

- `Awake()` wires `_thread.HandleRequestTypeValue` / `_thread.HandleRequestTypeChildren`
- Base class handles `"request_ros2"` (SDF `<ros2>` block) and `"request_static_transforms"` (`_staticTfList`)
- Anything else falls through to `HandleCustomRequestMessage()` — two overloads:
  - `(in string requestType, in Any requestValue, ref DeviceMessage response)`
  - `(in string requestType, in List<messages.Param> requestChildren, ref DeviceMessage response)`
- Response helpers: `SetTransformInfoResponse`, `SetCameraInfoResponse`, `SetROS2CommonInfoResponse`, `SetEmptyResponse` (signatures in `Modules/Base/CLOiSimPlugin.CommonMethod.cs`)
