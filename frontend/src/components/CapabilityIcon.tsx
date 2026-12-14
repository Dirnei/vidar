import { CircleDot } from 'lucide-react';
import type { CapabilityDescriptor } from '../types';
import { ICONS } from './iconMap';

// An icon takes the colour
// of the text around it unless a colour is passed: colour says something about state, so it is
// the caller that knows it, never the kind of capability.

interface Props {
  /** A capability key or semantic type (`light`, `cover`, `temperature`, `heating`, ...). */
  capability: string;
  size?: number;
  color?: string;
}

export function CapabilityIcon({ capability, size = 16, color }: Props) {
  const Icon = ICONS[capability] ?? CircleDot;
  return (
    <Icon
      aria-hidden
      size={size}
      strokeWidth={1.6}
      color={color ?? 'currentColor'}
      style={{ flexShrink: 0 }}
    />
  );
}

export function primaryCapabilityIcon(capabilities: CapabilityDescriptor[] | string[]): string {
  const keys: string[] = capabilities.length > 0 && typeof capabilities[0] === 'object'
    ? (capabilities as CapabilityDescriptor[]).map(c => c.key)
    : capabilities as string[];
  const priority = ['camera', 'light', 'cover', 'switch', 'dimmer', 'contact', 'motion', 'temperature', 'humidity', 'power', 'energy', 'solarProduction', 'gridPower', 'consumption', 'action', 'battery', 'presence'];
  for (const p of priority) {
    if (keys.includes(p)) return p;
  }
  return keys[0] ?? 'switch';
}
