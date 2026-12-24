import { Text } from '@react-email/components';

/** The "LazyTax" wordmark as text, so it shows with images off. */
export const Header = () => (
  <Text className="font-wordmark font-bold text-[28px] leading-[1.3] text-ink m-0 mb-6">
    Lazy<span className="text-link">Tax</span>
  </Text>
);
