const fs = require('fs');
const path = require('path');

// Let's mock react-native, @expo/vector-icons, etc.
const Module = require('module');
const originalRequire = Module.prototype.require;

const mockComponent = (name) => {
  const Comp = (props) => ({ type: name, props, children: props?.children });
  Comp.displayName = name;
  return Comp;
};

Module.prototype.require = function (request) {
  if (request === 'react-native') {
    return {
      View: mockComponent('View'),
      Text: mockComponent('Text'),
      Image: mockComponent('Image'),
      ActivityIndicator: mockComponent('ActivityIndicator'),
      StyleSheet: {
        create: (styles) => styles,
      },
      ScrollView: mockComponent('ScrollView'),
      FlatList: mockComponent('FlatList'),
      RefreshControl: mockComponent('RefreshControl'),
      Pressable: mockComponent('Pressable'),
      Platform: { OS: 'android', select: (obj) => obj.android || obj.default },
      Modal: mockComponent('Modal'),
      Linking: {
        canOpenURL: async () => true,
        openURL: async () => {},
      },
      Dimensions: {
        get: () => ({ width: 375, height: 812 }),
      },
      PixelRatio: {
        roundToNearestPixel: (x) => Math.round(x),
      },
    };
  }
  if (request === '@expo/vector-icons') {
    return {
      Ionicons: mockComponent('Ionicons'),
    };
  }
  if (request === 'react-native-safe-area-context') {
    return {
      useSafeAreaInsets: () => ({ top: 44, bottom: 34, left: 0, right: 0 }),
      SafeAreaProvider: mockComponent('SafeAreaProvider'),
    };
  }
  if (request === 'expo-linear-gradient') {
    return {
      LinearGradient: mockComponent('LinearGradient'),
    };
  }
  return originalRequire.apply(this, arguments);
};

// Set up Babel register
require(path.join(__dirname, '../mobile/node_modules/@babel/register'))({
  presets: [require.resolve(path.join(__dirname, '../mobile/node_modules/babel-preset-expo'))],
  only: [/mobile/],
});

const React = require('react');

async function runTest() {
  console.log('Loading TeamPresence...');
  const TeamPresence = require('../mobile/Components/TeamPresence').default;
  const { UiProvider } = require('../mobile/Components/ui/UiProvider');

  console.log('TeamPresence loaded successfully.');

  // Test rendering TeamPresenceScreen
  const mockUserInfo = {
    id: 1,
    name: 'Admin User',
    roles: ['Administrator'],
  };

  // Mock useState, useEffect, etc. by running the component function
  console.log('Attempting to call TeamPresenceScreen...');
  try {
    const element = React.createElement(TeamPresence, {
      navigation: {
        navigate: () => {},
        goBack: () => {},
        reset: () => {},
      },
      userInfo: mockUserInfo,
      unreadCount: 0,
      onNotificationsPress: () => {},
      showAlert: () => {},
    });

    console.log('Element created:', element.type.name);

    // Let's test mapItem with different sample attendance data
    console.log('Testing data mapper logic...');
  } catch (err) {
    console.error('ERROR during render:', err);
  }
}

runTest();
