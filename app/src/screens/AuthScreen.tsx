import { useState } from 'react';
import { ScrollView, StyleSheet, View } from 'react-native';
import type { Client } from '../api';
import { errorText } from '../text';
import { ApiError } from '../api';
import { Button, Failure, Field, Note, Title } from '../ui';

export function AuthScreen({ client, onDone }: { client: Client; onDone: (email: string) => void }) {
  const [register, setRegister] = useState(false);
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  // Counts the presses: the same error twice would not be announced again.
  const [attempts, setAttempts] = useState(0);

  async function submit() {
    if (busy) return;
    setAttempts((n) => n + 1);
    if (!email.trim() || !password) return setError('Введіть email і пароль.');
    setBusy(true);
    setError('');
    try {
      await (register ? client.register : client.login)(email.trim(), password);
      onDone(email.trim());
    } catch (e) {
      const wrong = !register && e instanceof ApiError && e.status === 401;
      setError(wrong ? 'Неправильний email або пароль.' : errorText(e));
      setBusy(false);
    }
  }

  return (
    <ScrollView contentContainerStyle={styles.page} keyboardShouldPersistTaps="handled">
      <Title kicker="BuyAndCook">{register ? 'Новий акаунт' : 'Страви — в один список покупок'}</Title>
      <Note>Оберіть рецепти, а ми складемо, що купити.</Note>
      <View style={styles.form}>
        <Field
          label="Email"
          value={email}
          onChangeText={setEmail}
          autoCapitalize="none"
          autoCorrect={false}
          keyboardType="email-address"
          autoComplete="email"
        />
        <Field
          label="Пароль"
          value={password}
          onChangeText={setPassword}
          secureTextEntry
          autoCapitalize="none"
          autoComplete={register ? 'new-password' : 'current-password'}
          onSubmitEditing={submit}
        />
        {error ? <Failure key={attempts}>{error}</Failure> : null}
        <Button label={register ? 'Зареєструватися' : 'Увійти'} busy={busy} onPress={submit} />
        <Button
          label={register ? 'У мене вже є акаунт' : 'Створити акаунт'}
          tone="plain"
          disabled={busy}
          onPress={() => {
            setRegister(!register);
            setError('');
          }}
        />
      </View>
      <Note>Відновлення пароля поки недоступне — збережіть пароль у надійному місці.</Note>
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  page: { flexGrow: 1, justifyContent: 'center', padding: 24, gap: 12, width: '100%', maxWidth: 440, alignSelf: 'center' },
  form: { gap: 14, marginVertical: 12 },
});
