import { useCallback, useEffect, useState, type ReactNode } from 'react';
import {
  AccessibilityInfo,
  ActivityIndicator,
  Image,
  Platform,
  Pressable,
  StyleSheet,
  Text,
  TextInput,
  View,
  type TextInputProps,
} from 'react-native';
import { errorText, firstGrapheme } from './text';
import { color, font } from './theme';

/** Runs `load` on mount and whenever it changes; `reload` retries. */
export function useLoad<T>(load: () => Promise<T>) {
  const [state, setState] = useState<{ data?: T; error?: string }>({});
  const [attempt, setAttempt] = useState(0);
  useEffect(() => {
    let current = true;
    setState({});
    load().then(
      (data) => current && setState({ data }),
      (error) => current && setState({ error: errorText(error) }),
    );
    return () => {
      current = false;
    };
  }, [load, attempt]);
  return { ...state, reload: useCallback(() => setAttempt((n) => n + 1), []) };
}

export function Title({ children, kicker }: { children: ReactNode; kicker?: string }) {
  return (
    <View style={styles.titleBlock}>
      {kicker ? <Text style={styles.kicker}>{kicker}</Text> : null}
      <Text accessibilityRole="header" style={styles.title}>
        {children}
      </Text>
    </View>
  );
}

type ButtonProps = {
  label: string;
  onPress: () => void;
  tone?: 'beet' | 'dill' | 'plain';
  busy?: boolean;
  disabled?: boolean;
};

export function Button({ label, onPress, tone = 'beet', busy, disabled }: ButtonProps) {
  const plain = tone === 'plain';
  return (
    <Pressable
      accessibilityRole="button"
      disabled={busy || disabled}
      onPress={onPress}
      style={({ pressed }) => [
        styles.button,
        { backgroundColor: plain ? color.card : color[tone] },
        pressed && styles.pressed,
        (busy || disabled) && { opacity: 0.6 },
      ]}
    >
      {busy ? (
        <ActivityIndicator color={plain ? color.ink : color.card} />
      ) : (
        <Text style={[styles.buttonText, plain && { color: color.ink }]}>{label}</Text>
      )}
    </Pressable>
  );
}

export function Field({ label, error, ...props }: TextInputProps & { label: string; error?: string }) {
  return (
    <View style={{ gap: 4 }}>
      <Text style={styles.label}>{label}</Text>
      <TextInput
        accessibilityLabel={label}
        accessibilityHint={error}
        placeholderTextColor={color.muted}
        {...props}
        style={[styles.input, props.multiline && styles.multiline, !!error && { borderColor: color.beet }]}
      />
      {error ? <Note tone="beet">{error}</Note> : null}
    </View>
  );
}

export function Note({ children, tone = 'muted' }: { children: ReactNode; tone?: 'muted' | 'beet' }) {
  return <Text style={[styles.note, { color: color[tone] }]}>{children}</Text>;
}

/** The error of a press, read out by screen readers. To have the same text read again, mount a new one. */
export function Failure({ children }: { children: string }) {
  useEffect(() => {
    // Not a live region: VoiceOver has none, and TalkBack can miss one that mounts with its text.
    // Queued (iOS only), so that the focus leaving a removed button does not cut it off.
    if (Platform.OS !== 'web') AccessibilityInfo.announceForAccessibilityWithOptions(children, { queue: true });
  }, [children]);
  // On the web the role is enough: with aria-live too, VoiceOver in iOS Safari can read it twice.
  return (
    <Text accessibilityRole="alert" style={[styles.note, { color: color.beet }]}>
      {children}
    </Text>
  );
}

export function Loading({ error, reload }: { error?: string; reload: () => void }) {
  return (
    <View style={styles.loading}>
      {error ? (
        <>
          <Failure>{error}</Failure>
          <Button label="Спробувати ще раз" tone="plain" onPress={reload} />
        </>
      ) : (
        <ActivityIndicator size="large" color={color.beet} accessibilityLabel="Завантаження" />
      )}
    </View>
  );
}

/** Recipe photo, or a coloured tile with the first letter when there is none. */
export function Picture({ uri, name, height }: { uri: string | null; name: string; height: number }) {
  const [failed, setFailed] = useState(false);
  if (uri && !failed) {
    return (
      <Image
        source={{ uri }}
        accessibilityLabel={name}
        onError={() => setFailed(true)}
        resizeMode="cover"
        style={{ width: '100%', height }}
      />
    );
  }
  const tones = [color.beet, color.dill, color.yolk];
  const tone = tones[[...name].reduce((sum, c) => sum + c.charCodeAt(0), 0) % tones.length];
  return (
    <View style={[styles.placeholder, { height, backgroundColor: tone }]}>
      <Text style={[styles.letter, { fontSize: height * 0.5 }, tone === color.yolk && { color: color.ink }]}>
        {firstGrapheme(name)}
      </Text>
    </View>
  );
}

const styles = StyleSheet.create({
  titleBlock: { gap: 4, marginBottom: 4 },
  kicker: { fontFamily: font.strong, fontSize: 12, letterSpacing: 2, textTransform: 'uppercase', color: color.beet },
  title: { fontFamily: font.display, fontSize: 26, lineHeight: 34, color: color.ink },
  button: {
    minHeight: 50,
    paddingHorizontal: 18,
    paddingVertical: 12,
    borderRadius: 14,
    borderWidth: 2,
    borderColor: color.ink,
    alignItems: 'center',
    justifyContent: 'center',
    boxShadow: `3px 3px 0px ${color.ink}`,
  },
  pressed: { transform: [{ translateX: 3 }, { translateY: 3 }], boxShadow: `0px 0px 0px ${color.ink}` },
  buttonText: { fontFamily: font.strong, fontSize: 16, color: color.card, textAlign: 'center' },
  label: { fontFamily: font.strong, fontSize: 13, color: color.muted },
  input: {
    fontFamily: font.body,
    fontSize: 16,
    color: color.ink,
    backgroundColor: color.card,
    borderWidth: 2,
    borderColor: color.ink,
    borderRadius: 12,
    paddingHorizontal: 14,
    minHeight: 50,
  },
  multiline: { minHeight: 90, paddingVertical: 12, textAlignVertical: 'top' },
  note: { fontFamily: font.body, fontSize: 14, lineHeight: 20 },
  loading: { padding: 32, gap: 16, alignItems: 'center' },
  placeholder: { alignItems: 'center', justifyContent: 'center' },
  letter: { fontFamily: font.display, color: color.card },
});
