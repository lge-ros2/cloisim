---
applyTo: "Assets/Scripts/CLOiSimPlugins/**"
---

# Plugin Instructions

Plugins inherit `CLOiSimPlugin` and bridge devices to the external ROS 2 bridge over NetMQ.

## Key Rules

- Set `_type` in `OnAwake()` — valid values are `ICLOiSimPlugin.Type` in `Modules/Base/CLOiSimPlugin.cs`
- Register ports and add threads in `OnStart()`: `AddThread(port, threadFunction, device)`
- Do not write teardown — base `OnDestroy()` joins threads (50 ms timeout), disposes transport, deallocates ports
- Put plugin-specific service requests in a `HandleCustomRequestMessage()` override
- Plugin class names must resolve via `Type.GetType()` from the SDF `filename` attribute
- Use the `messages = cloisim.msgs` namespace alias

## Transport Registration

| Method | Socket | Direction | Use |
|--------|--------|-----------|-----|
| `RegisterTxDevice(out port, key)` | PUB | Sim → Bridge | Sensor data |
| `RegisterRxDevice(out port, key)` | SUB | Bridge → Sim | Commands |
| `RegisterServiceDevice(out port, key)` | REP | Bridge ↔ Sim | Request/reply |
| `RegisterClientDevice(out port, key)` | REQ | Sim → Bridge | Outbound requests |

## More Detail

- New plugin walkthrough and code templates: `.github/skills/add-new-plugin/SKILL.md`
- Lifecycle, thread functions, service requests, hash keys: `.github/instructions/reference/plugins-reference.md`
- Port allocation (`BridgeManager`): `core.instructions.md`
