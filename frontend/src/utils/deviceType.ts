// What kind of thing a device is, as a label and an icon. The device class comes from the
// platform (declared by the integration or inferred there from the capability types); the
// frontend never guesses it from capability keys.

interface DeviceTypeInfo {
  label: string;
  // A CapabilityIcon name.
  icon: string;
}

const DEVICE_TYPES: Record<string, DeviceTypeInfo> = {
  light: { label: 'Light', icon: 'light' },
  switch: { label: 'Switch', icon: 'switch' },
  cover: { label: 'Cover', icon: 'cover' },
  sensor: { label: 'Sensor', icon: 'temperature' },
  motion_sensor: { label: 'Motion Sensor', icon: 'motion' },
  contact_sensor: { label: 'Contact Sensor', icon: 'contact' },
  remote: { label: 'Remote', icon: 'action' },
  presence: { label: 'Client', icon: 'presence' },
  power_meter: { label: 'Power Monitor', icon: 'power' },
  climate: { label: 'Climate', icon: 'temperature' },
  fan: { label: 'Fan', icon: 'switch' },
  vacuum: { label: 'Vacuum', icon: 'switch' },
  tv: { label: 'TV', icon: 'switch' },
  media_player: { label: 'Media Player', icon: 'switch' },
  printer: { label: '3D Printer', icon: 'switch' },
  camera: { label: 'Camera', icon: 'camera' },
  appliance: { label: 'Appliance', icon: 'switch' },
  energy_system: { label: 'Energy System', icon: 'solarProduction' },
  weather_station: { label: 'Weather Station', icon: 'temperature' },
  network_switch: { label: 'Network Switch', icon: 'presence' },
  network_router: { label: 'Network Router', icon: 'presence' },
  network_access_point: { label: 'Network AccessPoint', icon: 'presence' },
  unknown: { label: 'Unknown', icon: 'switch' },
};

/** The type label for a device class; a class without a built-in label is shown as itself. */
export function deviceTypeLabel(deviceClass: string | null | undefined): string {
  if (!deviceClass) return DEVICE_TYPES.unknown.label;
  return DEVICE_TYPES[deviceClass]?.label ?? deviceClass;
}

/** The CapabilityIcon name for a device class. */
export function deviceTypeIcon(deviceClass: string | null | undefined): string {
  return DEVICE_TYPES[deviceClass ?? 'unknown']?.icon ?? DEVICE_TYPES.unknown.icon;
}
