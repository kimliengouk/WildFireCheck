import Foundation
import CoreLocation

/// One-shot location ("where am I?") plus ZIP code / address lookups using Apple's geocoder.
final class LocationService: NSObject, CLLocationManagerDelegate {
    static let shared = LocationService()

    private let manager = CLLocationManager()
    private var waiting: [CheckedContinuation<CLLocationCoordinate2D?, Never>] = []

    override init() {
        super.init()
        manager.delegate = self
        manager.desiredAccuracy = kCLLocationAccuracyHundredMeters
    }

    var isDenied: Bool {
        let s = manager.authorizationStatus
        return s == .denied || s == .restricted
    }

    /// Asks for permission the first time, then returns the current position (nil if not allowed or not found).
    func currentLocation() async -> CLLocationCoordinate2D? {
        if isDenied { return nil }
        return await withCheckedContinuation { cont in
            DispatchQueue.main.async {
                self.waiting.append(cont)
                if self.manager.authorizationStatus == .notDetermined {
                    self.manager.requestWhenInUseAuthorization()   // answer arrives in locationManagerDidChangeAuthorization
                } else {
                    self.manager.requestLocation()
                }
            }
        }
    }

    func locationManagerDidChangeAuthorization(_ manager: CLLocationManager) {
        switch manager.authorizationStatus {
        case .authorizedWhenInUse, .authorizedAlways:
            if !waiting.isEmpty { manager.requestLocation() }
        case .denied, .restricted:
            finish(nil)
        default:
            break
        }
    }

    func locationManager(_ manager: CLLocationManager, didUpdateLocations locations: [CLLocation]) {
        finish(locations.last?.coordinate)
    }

    func locationManager(_ manager: CLLocationManager, didFailWithError error: Error) {
        finish(manager.location?.coordinate)
    }

    private func finish(_ c: CLLocationCoordinate2D?) {
        DispatchQueue.main.async {
            let list = self.waiting
            self.waiting.removeAll()
            list.forEach { $0.resume(returning: c) }
        }
    }

    // MARK: Geocoding

    struct Place {
        let coordinate: CLLocationCoordinate2D
        let label: String
        let zip: String?
    }

    /// "92887" → Yorba Linda, CA
    func lookupZip(_ zip: String) async -> Place? {
        await geocode("\(zip), USA")
    }

    /// Full home address for alert sign-up
    func geocode(_ text: String) async -> Place? {
        do {
            let marks = try await CLGeocoder().geocodeAddressString(text)
            guard let m = marks.first, let loc = m.location else { return nil }
            let city = [m.locality, m.administrativeArea].compactMap { $0 }.joined(separator: ", ")
            return Place(coordinate: loc.coordinate, label: city.isEmpty ? text : city, zip: m.postalCode)
        } catch {
            return nil
        }
    }

    /// Coordinates → 5-digit ZIP code (for "Use my current location" in alert sign-up)
    func zip(at c: CLLocationCoordinate2D) async -> String? {
        do {
            let marks = try await CLGeocoder().reverseGeocodeLocation(CLLocation(latitude: c.latitude, longitude: c.longitude))
            guard let pc = marks.first?.postalCode, let r = pc.range(of: #"\d{5}"#, options: .regularExpression) else { return nil }
            return String(pc[r])
        } catch {
            return nil
        }
    }

    /// Coordinates → "Yorba Linda, CA" (for the header)
    func placeName(_ c: CLLocationCoordinate2D) async -> String? {
        do {
            let marks = try await CLGeocoder().reverseGeocodeLocation(CLLocation(latitude: c.latitude, longitude: c.longitude))
            guard let m = marks.first else { return nil }
            let city = [m.locality, m.administrativeArea].compactMap { $0 }.joined(separator: ", ")
            return city.isEmpty ? nil : city
        } catch {
            return nil
        }
    }
}
