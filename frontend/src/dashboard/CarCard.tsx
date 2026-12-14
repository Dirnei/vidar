import { Car, Lock, LockOpen, MapPin, MapPinOff, Route, Thermometer } from 'lucide-react';
import type { Device } from '../types';
import { describeVehicle } from './vehicleModel';

/**
 * A car as a card: the charge level is the card's fill, and while it charges the stretch up to
 * its charge limit is drawn in the colour of a value that is on its way. Every car card has the
 * same size.
 */
export function CarCard({ device }: { device: Device }) {
  const model = describeVehicle(device);
  const classes = ['car', model.status, model.unreachable ? 'unreachable' : ''].filter(Boolean).join(' ');

  return (
    <section className={classes} aria-label={model.label}>
      <span aria-hidden className="car-fill" style={{ width: `${model.fill}%` }} />
      {model.pendingWidth > 0 && (
        <span aria-hidden className="car-pending" style={{ left: `${model.pendingFrom}%`, width: `${model.pendingWidth}%` }} />
      )}
      <div className="car-top">
        <Car aria-hidden size={22} strokeWidth={1.6} />
        <strong className="car-name">{device.name}</strong>
        <span className="car-level">{model.level === null ? '' : `${Math.round(model.level)}%`}</span>
      </div>
      <div className="car-status">{model.statusText}</div>
      <div className="car-meta">
        {model.atHome !== null && (
          <span>
            {model.atHome ? <MapPin aria-hidden size={14} strokeWidth={1.6} /> : <MapPinOff aria-hidden size={14} strokeWidth={1.6} />}
            {model.atHome ? 'At home' : 'Away'}
          </span>
        )}
        {model.rangeKm !== null && (
          <span><Route aria-hidden size={14} strokeWidth={1.6} />{Math.round(model.rangeKm)} km</span>
        )}
        {model.locked !== null && (
          <span>
            {model.locked ? <Lock aria-hidden size={14} strokeWidth={1.6} /> : <LockOpen aria-hidden size={14} strokeWidth={1.6} />}
            {model.locked ? 'Locked' : 'Unlocked'}
          </span>
        )}
        {model.insideTemperature !== null && (
          <span><Thermometer aria-hidden size={14} strokeWidth={1.6} />{Math.round(model.insideTemperature)}° inside</span>
        )}
      </div>
    </section>
  );
}
