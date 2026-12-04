import React from 'react';
import type { CapabilityDescriptor, Device } from '../types';
import { ToggleSwitch } from '../components/ToggleSwitch';
import { SliderControl } from '../components/SliderControl';
import { CapabilityIcon } from '../components/CapabilityIcon';
import { ColorWheel, ColorTempSlider } from '../components/ColorPicker';
import { byType } from './registry';
import { capCardStyle, capLabelStyle, Indicator } from './cardParts';

// The card of a composite capability of type `light`. Which controls exist comes from the fields
// the light declares as commandable, not from what happens to be in its state; a command is an
// object of the fields being changed, sent under the key the device declares the light with.

interface Props {
  cap: CapabilityDescriptor;
  device: Device;
  state: Record<string, unknown>;
  cmd: (capabilityKey: string, value: unknown) => void;
  /** Appended inside the card (the rejection reason of the card's last command). */
  children?: React.ReactNode;
}

const subLabelStyle: React.CSSProperties = {
  fontSize: 10, fontWeight: 600, textTransform: 'uppercase', letterSpacing: '0.06em',
  color: 'var(--text-muted)',
};

export function LightCard({ cap, device, state, cmd, children }: Props) {
  const lightState = state[cap.key] as Record<string, unknown> | undefined;
  const isOn = lightState?.on === true;
  const lightField = (key: string) => cap.fields?.find(f => f.key === key && f.commandable);
  // The platform always fills a light's fields; without any, assume what every light accepts.
  const undeclared = cap.commandable && !cap.fields;
  const hasOnOff = undeclared || !!lightField('on');
  const hasBrightness = undeclared || !!lightField('brightness');
  const colorTempField = lightField('color_temp');
  const hasColorTemp = !!colorTempField;
  const hasColor = !!lightField('color_h') && !!lightField('color_s');
  const brightness = typeof lightState?.brightness === 'number' ? (lightState.brightness as number) : 0;
  const colorTempMin = colorTempField?.min ?? 153;
  const colorTempMax = colorTempField?.max ?? 500;
  const colorTemp = typeof lightState?.color_temp === 'number' ? (lightState.color_temp as number) : colorTempMin;
  const colorH = typeof lightState?.color_h === 'number' ? (lightState.color_h as number) : 0;
  const colorS = typeof lightState?.color_s === 'number' ? (lightState.color_s as number) : 0;
  const colorMode = lightState?.color_mode as string | undefined;

  // RGBW / tunable-white lights may declare flat sibling capabilities next to the composite
  // light {on, brightness} — distinct from colour fields nested inside the light's own state.
  const colorCap = byType(device, 'light.color');
  const whiteCap = byType(device, 'light.white');
  const colorTempCap = byType(device, 'light.color_temperature');
  const rawHex = colorCap ? state[colorCap.key] : undefined;
  const hexColor = typeof rawHex === 'string' ? rawHex : undefined;
  const isValidHex = !!hexColor && /^#[0-9a-fA-F]{6}$/.test(hexColor);
  const rawWhite = whiteCap ? state[whiteCap.key] : undefined;
  const whiteLevel = typeof rawWhite === 'number' ? rawWhite : 0;
  const kelvinMin = colorTempCap?.min ?? 2700;
  const kelvinMax = colorTempCap?.max ?? 6500;
  const rawKelvin = colorTempCap ? state[colorTempCap.key] : undefined;
  const kelvin = typeof rawKelvin === 'number' ? rawKelvin : kelvinMin;

  const hasExtras = hasColor || hasColorTemp || !!colorCap || !!whiteCap || !!colorTempCap;

  return (
    <div style={{ ...capCardStyle, gridColumn: hasExtras ? 'span 2' : undefined }}>
      <Indicator color="var(--accent-primary)" />
      <div style={capLabelStyle}><CapabilityIcon capability="light" size={13} />Light</div>
      <div style={{ display: 'flex', alignItems: 'center', gap: 12, marginTop: 6 }}>
        {hasOnOff && <ToggleSwitch checked={isOn} onChange={v => cmd(cap.key, { on: v })} />}
        <span style={{ fontSize: 14, fontWeight: 500, color: isOn ? 'var(--accent-primary)' : 'var(--text-muted)' }}>
          {isOn ? (hasBrightness ? `${Math.round(brightness)}%` : 'On') : 'Off'}
        </span>
      </div>
      {hasBrightness && (
        <div style={{ marginTop: 14 }}>
          <div style={{ ...subLabelStyle, marginBottom: 6 }}>Brightness</div>
          <SliderControl value={brightness} className="slider-dimmer" accentColor="var(--accent-primary)" onCommit={v => cmd(cap.key, { brightness: v })} />
        </div>
      )}
      <div style={{ display: 'flex', gap: 20, marginTop: 16, flexWrap: 'wrap' }}>
        {hasColor && (
          <div>
            <div style={{ ...subLabelStyle, color: colorMode === 'xy' || colorMode === 'hs' ? 'var(--accent-primary)' : 'var(--text-muted)', marginBottom: 8 }}>Color</div>
            <ColorWheel
              hue={colorH}
              saturation={colorS}
              onCommit={(h, s) => cmd(cap.key, { color_h: h, color_s: s })}
            />
          </div>
        )}
        {hasColorTemp && (
          <div style={{ flex: 1, minWidth: 180 }}>
            <div style={{ ...subLabelStyle, color: colorMode === 'color_temp' ? 'var(--accent-primary)' : 'var(--text-muted)', marginBottom: 8 }}>Color Temperature</div>
            <ColorTempSlider
              value={colorTemp}
              min={colorTempMin}
              max={colorTempMax}
              onCommit={v => cmd(cap.key, { color_temp: v })}
            />
          </div>
        )}
        {colorCap && (
          <div>
            <div style={{ ...subLabelStyle, marginBottom: 8 }}>Color</div>
            <input
              type="color"
              value={isValidHex ? hexColor : '#ffffff'}
              onChange={e => cmd(colorCap.key, e.target.value)}
              style={{
                width: 56, height: 32, padding: 0, border: '1px solid var(--border-default)',
                borderRadius: 'var(--radius-sm)', background: 'none', cursor: 'pointer',
              }}
            />
          </div>
        )}
        {colorTempCap && (
          <div style={{ flex: 1, minWidth: 180 }}>
            <div style={{ ...subLabelStyle, marginBottom: 8 }}>Color Temperature</div>
            <ColorTempSlider
              value={kelvin}
              min={kelvinMin}
              max={kelvinMax}
              mode="kelvin"
              onCommit={v => cmd(colorTempCap.key, v)}
            />
          </div>
        )}
        {whiteCap && (
          <div style={{ flex: 1, minWidth: 180 }}>
            <div style={{ ...subLabelStyle, marginBottom: 8 }}>White · {Math.round(whiteLevel)}%</div>
            <SliderControl value={whiteLevel} min={0} max={100} className="slider-dimmer" accentColor="var(--accent-primary)" onCommit={v => cmd(whiteCap.key, v)} />
          </div>
        )}
      </div>
      {children}
    </div>
  );
}
