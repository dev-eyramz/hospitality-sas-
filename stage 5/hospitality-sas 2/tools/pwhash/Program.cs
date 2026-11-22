var password = args.Length > 0 ? args[0] : "Ch0pchOpP@nda1";
var hashFromDb = "$2a$12$9d85syWj3vUGSi6nLqE1PucoquPA7z/k7ac.p3D/1dmyrPi4NfBZK";
Console.WriteLine($"Password: {password}");
Console.WriteLine($"Hash from DB: {hashFromDb}");
Console.WriteLine($"Verify: {BCrypt.Net.BCrypt.Verify(password, hashFromDb)}");
