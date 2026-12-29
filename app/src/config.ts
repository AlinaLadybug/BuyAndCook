import { Platform } from 'react-native';

// Android emulators reach the host machine through 10.0.2.2.
const local = Platform.OS === 'android' ? 'http://10.0.2.2:5165' : 'http://localhost:5165';

export const API_URL = (process.env.EXPO_PUBLIC_API_URL || local).replace(/\/+$/, '');
