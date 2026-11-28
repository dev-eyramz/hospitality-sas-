import { useEffect, useRef } from 'react';
import * as L from 'leaflet';
import 'leaflet/dist/leaflet.css';

interface DeliveryTrackingMapProps {
  latitude: number;
  longitude: number;
  updatedAt: string | null;
}

export function DeliveryTrackingMap({ latitude, longitude, updatedAt }: DeliveryTrackingMapProps) {
  const containerRef = useRef<HTMLDivElement>(null);
  const mapRef = useRef<L.Map | null>(null);
  const markerRef = useRef<L.CircleMarker | null>(null);

  useEffect(() => {
    if (!containerRef.current) return;
    const map = L.map(containerRef.current, { scrollWheelZoom: false })
      .setView([latitude, longitude], 15);
    L.tileLayer('https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png', {
      maxZoom: 19,
      attribution: '&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a> contributors',
    }).addTo(map);
    markerRef.current = L.circleMarker([latitude, longitude], {
      radius: 9,
      color: '#ffffff',
      weight: 3,
      fillColor: '#0f766e',
      fillOpacity: 1,
    }).bindPopup('Rider’s latest location').addTo(map);
    mapRef.current = map;

    return () => {
      map.remove();
      mapRef.current = null;
      markerRef.current = null;
    };
  }, []);

  useEffect(() => {
    const map = mapRef.current;
    const marker = markerRef.current;
    if (!map || !marker) return;
    marker.setLatLng([latitude, longitude]);
    map.panTo([latitude, longitude]);
  }, [latitude, longitude]);

  return (
    <div className="mt-3 overflow-hidden rounded-lg border border-slate-200">
      <div ref={containerRef} className="h-56 w-full" aria-label="Live rider location map" />
      <p className="px-3 py-2 text-xs text-slate-600">
        {updatedAt
          ? `Live rider location · updated ${new Date(updatedAt).toLocaleTimeString()}`
          : 'Live rider location'}
      </p>
    </div>
  );
}
