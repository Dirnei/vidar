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
  /** Short line the integration attaches to its status ("Connected as a@b.c · 3 devices"). */
  detail?: string | null;
}

// How an integration describes itself. Declared by the plugin, relayed by the host: the frontend
// holds no built-in list of integrations, their settings fields or their add-device forms.
export interface PluginManifest {
  displayName: string;
  icon: string;
  description: string;
  settings: PluginField[];
  actions: PluginAction[];
  /** Per-device settings a user may change on the device page (e.g. a device's address). */
  deviceSettings?: PluginField[];
  /** Present when the integration signs in through the OAuth redirect flow. */
  oauth?: PluginOAuth | null;
  /** UI modules the integration delivers itself; an integration without any has no cards. */
  ui?: PluginUi | null;
}

export interface PluginUi {
  cards: PluginUiCard[];
}

// A device card an integration ships with its worker. It applies to that integration's devices
// only: those of `deviceClass`, or those declaring every type in `capabilityTypes`; with neither,
// all of them.
export interface PluginUiCard {
  asset: string;
  /** Address of the card's ES module, ready to import; it changes whenever the module changes. */
  url: string;
  deviceClass?: string | null;
  capabilityTypes?: string[] | null;
  /** True when the card presents every capability of the device. */
  coversAll: boolean;
  /** Otherwise: the capability types it presents; the rest is drawn generically beneath it. */
  covers?: string[] | null;
}

export interface PluginOAuth {
  authorizeEndpoint: string;
  scopes: string;
}

export interface PluginFieldOption {
  value: string;
  label: string;
}

export interface PluginField {
  key: string;
  label: string;
  type: 'text' | 'password' | 'number' | 'boolean' | 'select';
  placeholder: string | null;
  defaultValue: string | null;
  help: string | null;
  /** True for password fields and for any field the plugin flags secret: mask it. */
  secret: boolean;
  required: boolean;
  /** The choices of a `select` field. */
  options?: PluginFieldOption[] | null;
}

export interface PluginAction {
  id: string;
  label: string;
  /**
   * `add-device` actions become forms on the Setup page; `general` ones are buttons on the card;
   * a `step` is only reachable as the follow-up of another action.
   */
  kind: 'general' | 'add-device' | 'step';
  description: string | null;
  inputs: PluginField[];
  /**
   * The entry of a list this action belongs to (an account's name). Actions that share an item
   * are shown as that entry's row; the label then only says what the action does.
   */
  item?: string | null;
}

export interface PluginActionResult {
  outcome: 'ok' | 'pending' | 'error';
  message: string;
  /** Lines to list under the message, e.g. one per found device. */
  details?: string[] | null;
  /** A follow-up action of the same integration and the values to carry into it. */
  next?: PluginActionNext | null;
}

export interface PluginActionNext {
  actionId: string;
  values: Record<string, string>;
}

// A room of an external system (as reported by an integration) and the Vidar room it is mapped to.
export interface ExternalRoom {
  pluginId: string;
  /** Which instance of the external system the room belongs to (e.g. a controller's serial). */
  scope: string;
  externalRoomId: string;
  externalRoomName: string;
  vidarRoomId?: string | null;
  vidarRoomName?: string | null;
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

// --- Energy dashboard ---

export type ChargingAdviceKind = 'plug_in' | 'start' | 'raise' | 'reduce' | 'stop';

/** One thing the host suggests doing with a car, given the spare power. */
export interface ChargingAdvice {
  deviceId: string;
  name: string;
  kind: ChargingAdviceKind;
  /** The charging current the advice names, or null when it names none. */
  amps: number | null;
  /** The house battery is almost full. */
  urgent: boolean;
}

/** `GET /api/energy/summary`. Powers are watts. Without an energy system everything but `available` and `advice` is null. */
export interface EnergySummary {
  available: boolean;
  energySystemId?: string | null;
  solarW?: number | null;
  houseW?: number | null;
  consumptionW?: number | null;
  /** Above zero while the battery charges. */
  batteryW?: number | null;
  batteryLevel?: number | null;
  /** Above zero while buying, below zero while feeding in. */
  gridW?: number | null;
  spareW?: number | null;
  toBatteryW?: number | null;
  toGridW?: number | null;
  fromGridW?: number | null;
  fromBatteryW?: number | null;
  /** 0 to 16. */
  spareAmps?: number | null;
  /** Held for five minutes by the host; drives the green glow. */
  enough?: boolean | null;
  mainSource?: 'solar' | 'battery' | 'grid' | null;
  /** The most the inverter can deliver to the house, in watts: the scale of the power card. */
  inverterLimitW?: number | null;
  advice: ChargingAdvice[];
}

export interface EnergyTodayPoint {
  t: string;
  solarW: number | null;
  consumptionW: number | null;
}

/**
 * `GET /api/energy/today`: fifteen-minute averages since local midnight, as UTC instants. The last
 * point is the interval still in progress. Without an energy system every value is null.
 */
export interface EnergyToday {
  intervalMinutes: number;
  start: string;
  producedKwh: number;
  points: EnergyTodayPoint[];
}

// --- Calendar ---

/** One occurrence from a calendar's `events` resource. All-day events carry dates, `end` exclusive; `location` is left out when there is none. */
export interface CalendarEvent {
  id: string;
  title: string;
  start: string;
  end: string;
  allDay: boolean;
  location?: string | null;
  description?: string | null;
  /** Part of an event that repeats: it cannot be changed here, only removed with all repetitions. */
  recurring?: boolean;
}
