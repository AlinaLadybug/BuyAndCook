# BuyAndCook app (Expo: iOS, Android, web)

```sh
npm install
npm run mock                                            # fake API on :5170, optional
EXPO_PUBLIC_API_URL=http://localhost:5170 npm run web   # or: npm run ios / npm run android
npm test && npm run typecheck
npm run export                                          # static web build in dist/
```

`EXPO_PUBLIC_API_URL` defaults to `http://localhost:5165` (`http://10.0.2.2:5165` on the Android emulator).
A physical phone needs the computer's LAN address. Release builds need `https`.
The web build calls the API from the browser, so the API must allow its origin (CORS) unless both share one.
