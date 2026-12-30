const fs = require('fs');
const path = require('path');
const babel = require(path.join(__dirname, '../mobile/node_modules/@babel/core'));

// Read TeamPresence.js
const code = fs.readFileSync(path.join(__dirname, '../mobile/Components/TeamPresence.js'), 'utf8');

console.log('Transpiling TeamPresence.js...');
const transpiled = babel.transformSync(code, {
  presets: [
    require.resolve(path.join(__dirname, '../mobile/node_modules/babel-preset-expo')),
  ],
  filename: 'TeamPresence.js',
}).code;

console.log('Transpiled successfully. Lines:', transpiled.split('\n').length);
