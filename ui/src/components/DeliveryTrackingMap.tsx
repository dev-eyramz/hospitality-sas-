import { useEffect, useRef } from 'react';
import * as L from 'leaflet';
import 'leaflet/dist/leaflet.css';

export interface DeliveryCoordinate {
  latitude: number;
  longitude: number;
}

interface DeliveryTrackingMapProps {
  riderPosition?: DeliveryCoordinate | null;
  destination?: DeliveryCoordinate | null;
  updatedAt?: string | null;
  showDirections?: boolean;
}

export function DeliveryTrackingMap({
  riderPosition,
  destination,
  updatedAt,
  showDirections = false,
}: DeliveryTrackingMapProps) {
  const containerRef = useRef<HTMLDivElement>(null);
  const mapRef = useRef<L.Map | null>(null);
  const markersRef = useRef<L.LayerGroup | null>(null);

  useEffect(() => {
    if (!containerRef.current) return;
    const initialPoint = riderPosition ?? destination;
    if (!initialPoint) return;
    const map = L.map(containerRef.current, { scrollWheelZoom: false })
      .setView([initialPoint.latitude, initialPoint.longitude], 15);
    L.tileLayer('https://{s}.tile.openstreetmap.org/{z}/{x}/{y}.png', {
      maxZoom: 19,
      attribution: '&copy; <a href="https://www.openstreetmap.org/copyright">OpenStreetMap</a> contributors',
    }).addTo(map);
    markersRef.current = L.layerGroup().addTo(map);
    mapRef.current = map;

    return () => {
      map.remove();
      mapRef.current = null;
      markersRef.current = null;
    };
  }, []);

  useEffect(() => {
    const map = mapRef.current;
    const markers = markersRef.current;
    if (!map || !markers) return;
    markers.clearLayers();
    const points: L.LatLngExpression[] = [];

    if (riderPosition) {
      const point: L.LatLngExpression = [riderPosition.latitude, riderPosition.longitude];
      points.push(point);
      L.circleMarker(point, {
        radius: 9,
        color: '#ffffff',
        weight: 3,
        fillColor: '#0f766e',
        fillOpacity: 1,
      }).bindPopup('Rider’s latest location').addTo(markers);
    }

    if (destination) {
      const point: L.LatLngExpression = [destination.latitude, destination.longitude];
      points.push(point);
      L.circleMarker(point, {
        radius: 8,
        color: '#ffffff',
        weight: 3,
        fillColor: '#b45309',
        fillOpacity: 1,
      }).bindPopup('Delivery destination').addTo(markers);
    }

    if (points.length > 1) {
      map.fitBounds(L.latLngBounds(points), { padding: [32, 32], maxZoom: 15 });
    } else if (points[0]) {
      map.setView(points[0], 15);
    }
  }, [
    riderPosition?.latitude,
    riderPosition?.longitude,
    destination?.latitude,
    destination?.longitude,
  ]);

  const directionsUrl = riderPosition && destination
    ? `https://www.openstreetmap.org/directions?engine=fossgis_osrm_car&route=${encodeURIComponent(
      `${riderPosition.latitude},${riderPosition.longitude};${destination.latitude},${destination.longitude}`,
    )}`
    : null;

  return (
    <div className="overflow-hidden rounded-lg border border-gray-200">
      <div ref={containerRef} className="h-56 w-full" aria-label="Live delivery map" />
      <div className="flex flex-wrap items-center justify-between gap-2 px-3 py-2 text-xs text-gray-600">
        <span>
          {updatedAt
            ? `Last rider update ${new Date(updatedAt).toLocaleTimeString()}`
            : riderPosition
              ? 'Rider location'
              : 'Delivery destination'}
        </span>
        {showDirections && directionsUrl && (
          <a href={directionsUrl} target="_blank" rel="noopener noreferrer" className="font-medium text-teal-700 underline underline-offset-2">
            Open route in OpenStreetMap
          </a>
        )}
      </div>
    </div>
  );
}
