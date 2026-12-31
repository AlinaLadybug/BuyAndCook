import { useState } from 'react';
import { Linking, ScrollView, StyleSheet, Text, View } from 'react-native';
import type { Client } from '../api';
import { API_URL } from '../config';
import { errorText } from '../text';
import { color, font } from '../theme';
import { Button, Failure, Note, Title } from '../ui';

export function AccountScreen({ client }: { client: Client }) {
  const [confirming, setConfirming] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');

  async function remove() {
    setBusy(true);
    setError('');
    try {
      await client.deleteAccount();
    } catch (e) {
      setError(errorText(e));
      setBusy(false);
    }
  }

  return (
    <ScrollView contentContainerStyle={styles.page}>
      <Title kicker="Профіль">Акаунт</Title>
      <View style={styles.panel}>
        <Text style={styles.heading}>Кошик у «Сільпо»</Text>
        <Note>Відкриється сторінка в браузері. Увійдіть там із тим самим email і паролем.</Note>
        {/* A plain address: the token never goes into a URL. */}
        <Button label="Наповнити кошик «Сільпо»" tone="dill" onPress={() => Linking.openURL(`${API_URL}/silpo`)} />
      </View>
      <Note>Відновлення пароля поки недоступне.</Note>
      <Button label="Вийти" tone="plain" onPress={() => client.signOut()} />
      {confirming ? (
        <View style={styles.panel}>
          <Text style={styles.heading}>Видалити акаунт назавжди?</Text>
          <Note>Акаунт і план буде видалено. Це не можна скасувати.</Note>
          <Button label="Так, видалити" busy={busy} onPress={remove} />
          <Button
            label="Скасувати"
            tone="plain"
            disabled={busy}
            onPress={() => {
              setConfirming(false);
              // Kept, it would be announced again when the panel reopens.
              setError('');
            }}
          />
          {error ? <Failure>{error}</Failure> : null}
        </View>
      ) : (
        <Button label="Видалити акаунт" tone="plain" onPress={() => setConfirming(true)} />
      )}
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  page: { padding: 16, gap: 16, width: '100%', maxWidth: 520, alignSelf: 'center' },
  panel: { backgroundColor: color.card, borderWidth: 2, borderColor: color.ink, borderRadius: 16, padding: 16, gap: 12 },
  heading: { fontFamily: font.strong, fontSize: 18, color: color.ink },
});
