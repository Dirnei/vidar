import {
  Activity, Battery, BatteryCharging, Blinds, CalendarClock, CalendarDays, Camera, Car, CircleDot, Cloud, DoorOpen, Download,
  Droplets, Fan, Flame, Footprints, Gauge, Heater, Lightbulb, Lock, MapPin, Plug, PlugZap, Power, Printer, Refrigerator,
  Route, Router, Speaker, Sun, SunDim, Thermometer, ToggleRight, TriangleAlert, Tv, User, UtilityPole,
  Volume2, Zap,
  type LucideIcon,
} from 'lucide-react';
import type { CapabilityDescriptor } from '../types';

// Every icon of the app comes from one stroke set, drawn on one grid. This is the one place that
// says which drawing stands for which capability, semantic type or device class.

export const ICONS: Record<string, LucideIcon> = {
  // what a device does
  light: Lightbulb,
  dimmer: SunDim,
  level: SunDim,
  switch: ToggleRight,
  cover: Blinds,
  'cover.position': Blinds,
  fan: Fan,
  action: CircleDot,
  button: CircleDot,
  camera: Camera,
  'camera.snapshot': Camera,
  update: Download,
  // what a device measures
  temperature: Thermometer,
  humidity: Droplets,
  motion: Footprints,
  contact: DoorOpen,
  presence: User,
  battery: Battery,
  power: Zap,
  energy: Gauge,
  illuminance: Sun,
  pressure: Gauge,
  // energy system
  solarProduction: Sun,
  gridPower: UtilityPole,
  consumption: Plug,
  'energy.solar_power': Sun,
  'energy.grid_power': UtilityPole,
  'energy.consumption_power': Plug,
  'energy.battery_power': BatteryCharging,
  'energy.battery_level': Battery,
  // vehicle
  'vehicle.battery_level': Battery,
  'vehicle.range': Route,
  'vehicle.charging': BatteryCharging,
  'vehicle.charge_power': Zap,
  'vehicle.charge_current': PlugZap,
  'vehicle.charge_limit': Gauge,
  'vehicle.plugged_in': Plug,
  'vehicle.at_home': MapPin,
  'vehicle.locked': Lock,
  'vehicle.inside_temperature': Thermometer,
  // calendar
  'calendar.event_active': CalendarClock,
  'calendar.next_event': CalendarDays,
  'calendar.next_start': CalendarClock,
  'calendar.events_today': CalendarDays,
  // media
  media: Tv,
  speaker: Speaker,
  volume: Volume2,
  'media.volume': Volume2,
  // state shown on home and in a room
  heating: Flame,
  'climate.heating': Flame,
  climate: Heater,
  'climate.target_temperature': Heater,
  weather: Cloud,
  warning: TriangleAlert,
  running: Activity,
  off: Power,
  // device classes
  tv: Tv,
  media_player: Speaker,
  vacuum: CircleDot,
  printer: Printer,
  vehicle: Car,
  calendar: CalendarDays,
  appliance: Refrigerator,
  energy_system: BatteryCharging,
  weather_station: Cloud,
  power_meter: Zap,
  sensor: Thermometer,
  motion_sensor: Footprints,
  contact_sensor: DoorOpen,
  remote: CircleDot,
  network_switch: Router,
  network_router: Router,
  network_access_point: Router,
};

const PRIORITY = ['camera', 'light', 'cover', 'switch', 'dimmer', 'contact', 'motion', 'temperature', 'humidity', 'power', 'energy', 'solarProduction', 'gridPower', 'consumption', 'action', 'battery', 'presence'];

/** The icon of a device as a whole: by what it is, falling back to its most telling capability. */
export function deviceIconName(device: { deviceClass: string; capabilities: CapabilityDescriptor[] }): string {
  if (device.deviceClass in ICONS && device.deviceClass !== 'switch') return device.deviceClass;
  const typed = device.capabilities.map((c) => c.type).find((t): t is string => !!t && t in ICONS);
  if (typed) return typed;
  const keys = device.capabilities.map((c) => c.key);
  return PRIORITY.find((p) => keys.includes(p)) ?? keys[0] ?? 'switch';
}
