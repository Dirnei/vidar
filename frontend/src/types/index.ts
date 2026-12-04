export interface Room {
  id: string;
  name: string;
  isHome?: boolean;
}

export type ValueKind = 'Numeric' | 'Boolean' | 'String' | 'Enum' | 'Composite' | 'Trigger';

export type UnitType =
  | 'Watts' | 'Kilowatts'
  | 'WattHours' | 'KilowattHours'
  | 'Celsius' | 'Fahrenheit'
  | 'Percent'
  | 'Lux'
  | 'Hectopascals' | 'KilometersPerHour' | 'Millimeters' | 'Degrees' | 'UvIndex' | 'WattsPerSquareMeter'
  | 'Number'
  | 'Minutes'
  | 'OnOff' | 'OpenClosed' | 'Detected' | 'YesNo'
  | 'Text' | 'Url'
  | 'Action';

export interface CapabilityOption {
  value: number;
  label: string;
}

// One field of a composite capability (e.g. a light's `on`, `brightness`, `color_temp`).
export interface CapabilityField {
  key: string;
  label: string;
  kind: ValueKind;
  unit: UnitType;
  commandable: boolean;
  min?: number | null;
  max?: number | null;
  step?: number | null;
  values?: string[] | null;
  options?: CapabilityOption[] | null;
}

export interface CapabilityDescriptor {
  key: string;
  label: string;
  unit: UnitType;
  commandable: boolean;
  min?: number;
  max?: number;
  // When present, the capability is an enumerated choice rendered as a labeled dropdown.
  options?: CapabilityOption[];
  // Semantic type (`light`, `cover.position`, `media.volume`, ...); `generic` when not well-known.
  type?: string | null;
  // The shape of the value; drives the generic control.
  valueKind: ValueKind;
  step?: number | null;
  // Allowed text values of an enum capability.
  values?: string[] | null;
  // Fields of a composite capability; its state and commands are objects keyed by field key.
  fields?: CapabilityField[] | null;
}

export interface Device {
  id: string;
  name: string;
  roomId: string | null;
  communicationType: string;
  capabilities: CapabilityDescriptor[];
  // What kind of thing the device is (`light`, `tv`, `vacuum`, ...), from the platform.
  deviceClass: string;
  state: Record<string, unknown>;
  metadata: Record<string, string>;
  online?: boolean;
  settings?: Record<string, string>;
  groupId?: string;
  groupName?: string;
  // Effective health joined server-side with the owning integration's health (worst wins).
  health?: 'online' | 'unreachable';
  healthReason?: string | null;
  lastUpdated?: string | null;
}

export interface DeviceGroup {
  id: string;
  name: string;
  roomId: string;
  roomName: string | null;
  deviceIds: string[];
  capabilities: string[];
  state: Record<string, unknown> | null;
  online: boolean | null;
}

export interface DiscoveredDevice {
  id: string;
  nativeId: string;
  communicationType: string;
  capabilities: CapabilityDescriptor[];
  deviceClass: string;
  metadata: Record<string, string>;
}

export interface CommandPayload {
  capabilityKey: string;
  value: unknown;
}

export interface ConfigurePayload {
  name: string;
  roomId: string;
  settings?: Record<string, string>;
}


export interface StateHistoryEntry {
  capability: string;
  value: unknown;
  timestamp: string;
}

export interface CommandHistoryEntry {
  capability: string;
  value: unknown;
  source: string | null;
  timestamp: string;
}

export interface Application {
  id: string;
  name: string;
  type: 'provider' | 'consumer';
  enabled: boolean;
  status: 'starting' | 'running' | 'degraded' | 'error' | 'stopped' | 'unreachable' | 'unconfigured' | 'awaiting_auth';
  deviceCount: number;
  settings: Record<string, string>;
  errorMessage: string | null;
  manifest: PluginManifest;
}

// How an integration describes itself. Declared by the plugin, relayed by the host: the frontend
// holds no built-in list of integrations, their settings fields or their add-device forms.
export interface PluginManifest {
  displayName: string;
  icon: string;
  description: string;
  settings: PluginField[];
  actions: PluginAction[];
}

export interface PluginField {
  key: string;
  label: string;
  type: 'text' | 'password' | 'number' | 'boolean';
  placeholder: string | null;
  defaultValue: string | null;
  help: string | null;
  /** True for password fields and for any field the plugin flags secret: mask it. */
  secret: boolean;
  required: boolean;
}

export interface PluginAction {
  id: string;
  label: string;
  /** `add-device` actions become forms on the Setup page; `general` ones are buttons on the card. */
  kind: 'general' | 'add-device';
  description: string | null;
  inputs: PluginField[];
}

export interface PluginActionResult {
  outcome: 'ok' | 'pending' | 'error';
  message: string;
}

export interface WebhookRoute {
  routeKey: string;
  integrationId: string | null;
  authMode: 'None' | 'UrlSecret' | 'HeaderToken';
  path: string;
  headerName: string | null;
}

export interface FilterSection {
  key: string;
  label: string;
  options: FilterOption[];
}

export interface FilterOption {
  value: string;
  label: string;
  count: number;
}

export type ActiveFilters = Record<string, Set<string>>;

export interface WebhookEvent {
  payloadId: string;
  routeKey: string;
  integrationId: string | null;
  contentType: string;
  contentLength: number;
  receivedAt: string;
  status: 'pending' | 'handled' | 'failed';
  handledAt: string | null;
  error: string | null;
}

export interface WebhookEventPage {
  items: WebhookEvent[];
  totalCount: number;
}

export interface WebhookHandledEvent {
  payloadId: string;
  status: 'handled' | 'failed';
  error: string | null;
  handledAt: string;
}

export interface ThresholdRule {
  id: string;
  name: string;
  deviceId: string;
  capabilityKey: string;
  operator: ThresholdOperator;
  value: number;
  stringValue: string | null;
  eventName: string;
  enabled: boolean;
  resetValue: number | null;
}

export type ThresholdOperator =
  | 'GreaterThan'
  | 'LessThan'
  | 'GreaterThanOrEqual'
  | 'LessThanOrEqual'
  | 'CrossesAbove'
  | 'CrossesBelow'
  | 'BecomesTrue'
  | 'BecomesFalse'
  | 'Changes'
  | 'Equals'
  | 'NotEquals';

export interface ThresholdEventLog {
  id: string;
  ruleId: string;
  ruleName: string;
  eventName: string;
  deviceId: string;
  capabilityKey: string;
  currentValue: number;
  thresholdValue: number;
  stringValue: string | null;
  operator: ThresholdOperator;
  firedAt: string;
}

export interface ThresholdEventPage {
  items: ThresholdEventLog[];
  totalCount: number;
}

export interface DysonDevice {
  serial: string;
  productType: string;
  name: string;
  mqttPassword: string;
  variant: string | null;
  ip?: string | null;
}

export interface RoborockDevice {
  duid: string;
  name: string;
  model: string;
  localKey: string;
  ip: string;
}

export interface BambuPrinter {
  host: string;
  serial: string;
  model: string;
  name: string;
}

export interface DreoDevice {
  serial: string;
  model: string;
  name: string;
}

export interface LoxoneProbeResult {
  serial: string;
  controlCount: number;
  roomCount: number;
}

export interface LoxoneMiniserverSummary {
  serial: string;
  host: string;
}

export interface LoxoneAccount {
  connected: boolean;
  miniservers: LoxoneMiniserverSummary[];
}

export interface LoxoneRoomMapping {
  serial: string;
  roomUuid: string;
  roomName: string;
  vidarRoomId?: string | null;
  vidarRoomName?: string | null;
}
